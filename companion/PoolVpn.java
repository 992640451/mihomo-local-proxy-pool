package org.localprobe.ppmcompanion;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.content.Intent;
import android.net.LocalServerSocket;
import android.net.LocalSocket;
import android.net.VpnService;
import android.os.ParcelFileDescriptor;
import android.system.Os;
import android.system.OsConstants;
import android.system.StructPollfd;
import java.io.PrintWriter;
import java.io.DataInputStream;
import java.io.FileDescriptor;
import java.io.IOException;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.SecureRandom;
import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;

// The Android service owns the TUN independently of the ADB stream. A lost
// stream stops forwarding, but never removes the VPN routes.
public final class PoolVpn extends VpnService {
    private static final int MTU = 1400;
    static volatile String active;
    private volatile boolean stopped;
    private volatile LocalSocket peer;
    private LocalServerSocket server;
    private ParcelFileDescriptor tun;

    @Override protected void dump(FileDescriptor fd, PrintWriter out, String[] args) {
        if (active != null && tun != null) out.println("PPM_TUN=" + active.substring(0, 16));
    }

    @Override public int onStartCommand(Intent intent, int flags, int id) {
        String key = intent.getStringExtra("key");
        if (intent.getBooleanExtra("stop", false)) {
            if (active == null || active.equals(key)) { release(); stopSelf(); }
            return START_NOT_STICKY;
        }
        if (active != null) return START_NOT_STICKY;
        if (key == null || !key.matches("[a-f0-9]{64}")) { stopSelf(); return START_NOT_STICKY; }
        active = key;
        NotificationManager manager = getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel("tun", "整机代理", NotificationManager.IMPORTANCE_LOW));
        startForeground(2, new Notification.Builder(this, "tun")
            .setSmallIcon(android.R.drawable.stat_sys_upload)
            .setContentTitle("PPM · MuMu 整机代理")
            .setContentText("通过电脑端代理池转发，通道断开时暂停联网").setOngoing(true).build());
        try {
            server = new LocalServerSocket("ppm.tun." + key.substring(0, 16));
            tun = new Builder().setSession("PPM MuMu TUN").setMtu(MTU).setMetered(false)
                .addAddress("198.18.0.1", 30).addAddress("fdad:7070:6d00::1", 126)
                .addDnsServer("198.18.0.2").addDnsServer("fdad:7070:6d00::2")
                .addRoute("0.0.0.0", 0).addRoute("::", 0)
                .setBlocking(true).establish();
            if (tun == null) throw new IOException("VPN permission unavailable");
            new Thread(() -> listen(key), "ppm-vpn").start();
        } catch (Exception e) { stopSelf(); }
        return START_NOT_STICKY;
    }

    private void listen(String key) {
        while (!stopped) {
            try (LocalSocket socket = server.accept()) {
                peer = socket;
                if (stopped) return;
                socket.setSoTimeout(4500);
                DataInputStream in = new DataInputStream(socket.getInputStream());
                OutputStream out = socket.getOutputStream();
                authenticate(in, out, key);
                socket.setSoTimeout(15000);
                forward(in, out, socket);
            } catch (Exception e) {
                if (!stopped) android.os.SystemClock.sleep(150);
            } finally { peer = null; }
        }
    }

    private static void authenticate(DataInputStream in, OutputStream out, String key) throws Exception {
        byte[] nonces = new byte[64];
        new SecureRandom().nextBytes(nonces);
        in.readFully(nonces, 0, 32);
        out.write(nonces, 32, 32);
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(key.getBytes(StandardCharsets.US_ASCII), "HmacSHA256"));
        mac.update((byte)1);
        out.write(mac.doFinal(nonces));
        byte[] proof = new byte[32];
        in.readFully(proof);
        mac.update((byte)2);
        if (!MessageDigest.isEqual(proof, mac.doFinal(nonces))) throw new IOException("invalid gateway");
        out.write(1);
    }

    private void forward(DataInputStream in, OutputStream out, LocalSocket socket) throws Exception {
        FileDescriptor fd = tun.getFileDescriptor();
        Thread writer = new Thread(() -> {
            byte[] frame = new byte[MTU + 2];
            StructPollfd poll = new StructPollfd();
            poll.fd = fd;
            poll.events = (short) OsConstants.POLLIN;
            StructPollfd[] fds = {poll};
            try {
                while (!stopped && !Thread.currentThread().isInterrupted()) {
                    int n = Os.poll(fds, 1500) == 0 ? 0 : Os.read(fd, frame, 2, MTU);
                    if (n < 0) break;
                    frame[0] = (byte)(n >> 8);
                    frame[1] = (byte)n;
                    out.write(frame, 0, n + 2);
                }
            } catch (Exception ignored) {
                // The other direction or the system may already have closed the link.
            } finally { shutdown(socket); }
        }, "ppm-tun-reader");
        writer.start();
        try {
            byte[] packet = new byte[MTU];
            while (!stopped) {
                int n = in.readUnsignedShort();
                if (n > MTU) throw new IOException("invalid frame");
                if (n == 0) continue;
                in.readFully(packet, 0, n);
                if (Os.write(fd, packet, 0, n) != n) throw new IOException("short TUN write");
            }
        } finally {
            writer.interrupt();
            shutdown(socket);
            writer.join();
        }
    }

    private static void shutdown(LocalSocket socket) {
        if (socket == null) return;
        try { socket.shutdownInput(); } catch (IOException ignored) {}
        try { socket.shutdownOutput(); } catch (IOException ignored) {}
    }

    // Android holds a service binding for as long as the TUN is open.
    // Closing it only in onDestroy would deadlock explicit disconnect.
    private void release() {
        if (stopped) return;
        stopped = true;
        shutdown(peer);
        try { if (server != null) server.close(); } catch (IOException ignored) {}
        try { if (tun != null) tun.close(); } catch (IOException ignored) {}
        active = null;
    }

    @Override public void onDestroy() {
        release();
        super.onDestroy();
    }
}
