package org.localprobe.pathcheck;

import android.app.Activity;
import android.app.Instrumentation;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.os.Bundle;
import android.os.SystemClock;
import java.io.BufferedReader;
import java.io.IOException;
import java.io.InputStreamReader;
import java.net.InetSocketAddress;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.security.SecureRandom;
import java.net.Socket;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.TimeUnit;
import javax.net.ssl.HttpsURLConnection;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;
import javax.net.ssl.SSLParameters;

/** Runs as a separate Android UID. No VPN, proxy settings, launchable activity or arbitrary URL input. */
public final class PathCheck extends Instrumentation {
    private static final String ENDPOINT = "https://ipinfo.io/country";
    private static final int TIMEOUT = 4000;
    private boolean networkChecks;

    @Override public void onCreate(Bundle args) {
        super.onCreate(args);
        networkChecks = args != null && "full".equals(args.getString("network"));
        start();
    }

    // A real DNS query with a fresh transaction ID. Address literals avoid
    // asking Android's resolver to bootstrap this test.
    private static String dns(String server) throws IOException {
        byte[] request = {0,0,1,0,0,1,0,0,0,0,0,0,7,'e','x','a','m','p','l','e',3,'c','o','m',0,0,1,0,1};
        int id = new SecureRandom().nextInt();
        request[0] = (byte)(id >> 8);
        request[1] = (byte)id;
        try (DatagramSocket socket = new DatagramSocket()) {
            socket.connect(InetAddress.getByName(server), 53);
            socket.setSoTimeout(TIMEOUT);
            socket.send(new DatagramPacket(request, request.length));
            byte[] buffer = new byte[1500];
            DatagramPacket response = new DatagramPacket(buffer, buffer.length);
            socket.receive(response);
            return response.getLength() > request.length && buffer[0] == request[0] && buffer[1] == request[1]
                && (buffer[2] & 128) != 0 && (buffer[3] & 15) == 0 && buffer[7] != 0 ? "ok" : "unknown";
        }
    }

    private static String udp() throws IOException {
        // STUN binding check. Validate the reply without reading the mapped address.
        byte[] request = new byte[20];
        new SecureRandom().nextBytes(request);
        request[0] = 0; request[1] = 1; request[2] = request[3] = 0;
        request[4] = 0x21; request[5] = 0x12; request[6] = (byte)0xa4; request[7] = 0x42;
        try (DatagramSocket socket = new DatagramSocket()) {
            socket.connect(InetAddress.getByName("stun.cloudflare.com"), 3478);
            socket.setSoTimeout(TIMEOUT);
            socket.send(new DatagramPacket(request, request.length));
            byte[] buffer = new byte[1024];
            DatagramPacket response = new DatagramPacket(buffer, buffer.length);
            socket.receive(response);
            if (response.getLength() < 20 || buffer[0] != 1 || buffer[1] != 1) return "unknown";
            for (int i = 4; i < 20; i++) if (buffer[i] != request[i]) return "unknown";
            return "ok";
        }
    }

    private static String country(BufferedReader reader) throws IOException {
        String code = reader.readLine();
        return code != null && code.trim().matches("[A-Z]{2}") ? code.trim() : "unknown";
    }

    private static String platformHttps() throws IOException {
        HttpsURLConnection conn = (HttpsURLConnection) new URL(ENDPOINT).openConnection();
        conn.setConnectTimeout(TIMEOUT);
        conn.setReadTimeout(TIMEOUT);
        conn.setInstanceFollowRedirects(false);
        conn.setUseCaches(false);
        conn.setRequestProperty("Connection", "close");
        try {
            if (conn.getResponseCode() != 200) return "unknown";
            try (BufferedReader reader = new BufferedReader(new InputStreamReader(
                    conn.getInputStream(), StandardCharsets.US_ASCII))) {
                return country(reader);
            }
        } finally {
            conn.disconnect();
        }
    }

    private static String socketHttps() throws IOException {
        URL url = new URL(ENDPOINT);
        SSLSocketFactory factory = (SSLSocketFactory) SSLSocketFactory.getDefault();
        try (Socket tcp = new Socket()) {
            tcp.connect(new InetSocketAddress(url.getHost(), 443), TIMEOUT);
            tcp.setSoTimeout(TIMEOUT);
            try (SSLSocket socket = (SSLSocket) factory.createSocket(tcp, url.getHost(), 443, true)) {
                SSLParameters params = socket.getSSLParameters();
                params.setEndpointIdentificationAlgorithm("HTTPS");
                socket.setSSLParameters(params);
                socket.setSoTimeout(TIMEOUT);
                socket.startHandshake();
                String request = "GET " + url.getPath() + " HTTP/1.0\r\nHost: " + url.getHost()
                    + "\r\nAccept: text/plain\r\nConnection: close\r\n\r\n";
                socket.getOutputStream().write(request.getBytes(StandardCharsets.US_ASCII));
                BufferedReader reader = new BufferedReader(new InputStreamReader(
                    socket.getInputStream(), StandardCharsets.US_ASCII));
                String line = reader.readLine();
                if (line == null || !line.matches("HTTP/1\\.[01] 200.*")) return "unknown";
                for (int count = 0; count < 64; count++) {
                    line = reader.readLine();
                    if (line == null) return "unknown";
                    if (line.isEmpty()) return country(reader);
                }
                return "unknown";
            }
        }
    }

    private static String read(Future<String> check, long deadline) {
        try {
            return check.get(Math.max(0, deadline - System.nanoTime()), TimeUnit.NANOSECONDS);
        } catch (Exception error) {
            check.cancel(true);
            return "unknown";
        }
    }

    @Override public void onStart() {
        Bundle result = new Bundle();
        result.putString("ppm_vpn", "unknown");
        result.putString("ppm_https", "unknown");
        result.putString("ppm_socket", "unknown");
        ExecutorService checks = Executors.newFixedThreadPool(networkChecks ? 7 : 2);
        try {
            ConnectivityManager cm = getTargetContext().getSystemService(ConnectivityManager.class);
            Network before = cm.getActiveNetwork();
            for (int i = 0; i < 5 && before == null; i++) {
                SystemClock.sleep(80);
                before = cm.getActiveNetwork();
            }
            long deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(9);
            Future<String> platform = checks.submit(PathCheck::platformHttps);
            Future<String> socket = checks.submit(PathCheck::socketHttps);
            if (networkChecks) {
                Future<String> resolver = checks.submit(() -> dns("198.18.0.2"));
                Future<String> resolver6 = checks.submit(() -> dns("fdad:7070:6d00::2"));
                Future<String> datagram = checks.submit(PathCheck::udp);
                Future<String> udp4 = checks.submit(() -> dns("8.8.8.8"));
                Future<String> udp6 = checks.submit(() -> dns("2001:4860:4860::8888"));
                result.putString("ppm_dns", read(resolver, deadline));
                result.putString("ppm_dns6", read(resolver6, deadline));
                result.putString("ppm_stun", read(datagram, deadline));
                result.putString("ppm_udp4", read(udp4, deadline));
                result.putString("ppm_udp6", read(udp6, deadline));
            }
            String httpsResult = read(platform, deadline);
            String socketResult = read(socket, deadline);
            Network after = cm.getActiveNetwork();
            if (before == null || before.equals(after)) {
                NetworkCapabilities caps = after == null ? null : cm.getNetworkCapabilities(after);
                if (caps != null && before != null) {
                    result.putString("ppm_vpn", caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) ? "yes" : "no");
                }
                result.putString("ppm_https", httpsResult);
                result.putString("ppm_socket", socketResult);
            }
        } finally {
            checks.shutdownNow();
            finish(Activity.RESULT_OK, result);
        }
    }
}
