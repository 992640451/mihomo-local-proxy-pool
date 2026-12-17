package org.localprobe.ppmcompanion;

import android.net.*;
import android.os.*;
import android.system.*;
import android.util.Log;
import java.net.*;
import java.io.*;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.concurrent.*;

public final class LabVpn extends VpnService {
    private static final String TAG = "PpmLab";
    private volatile boolean stopped;
    private Thread worker;
    private final ExecutorService clients = Executors.newFixedThreadPool(5);
    private final Channel channel = new Channel();

    @Override public int onStartCommand(android.content.Intent intent,int flags,int id) {
        if(worker != null) return START_NOT_STICKY;
        final String run = intent.getStringExtra("run");
        int rounds = intent.getIntExtra("rounds",0);
        worker = new Thread(() -> {
            String summary = "未完成";
            boolean success = false;
            try {
                channel.run = run;
                summary = execute(rounds, intent.getIntExtra("checkPort", 0));
                success = true;
            } catch(Exception error) {
                summary = stopped ? "已停止" : "测试中断 · " + error.getClass().getSimpleName();
                Log.w(TAG, "ABORT " + run + " " + summary);
            } finally {
                closeLab();
                Dashboard.update(success ? "测试结束" : "已退出",summary,true);
                Log.i(TAG, "CLOSED " + run);
                stopSelf();
            }
        }, "ppm-lab");
        worker.start();
        return START_NOT_STICKY;
    }
    private void closeLab() {
        stopped = true;
        channel.close();
        clients.shutdownNow();
    }
    @Override public void onDestroy() {
        closeLab();
        if(worker != null) worker.interrupt();
        super.onDestroy();
    }
    @Override public void onRevoke() { closeLab(); super.onRevoke(); }

    private String execute(int rounds, int checkPort) throws Exception {
        if (rounds < 2 || rounds > 180 || channel.run == null || !channel.run.matches("[a-f0-9]{24}"))
            throw new IOException("Invalid session");
        channel.request(0,"START");
        Builder config = new Builder().setSession("PPM diagnostic only").setMtu(1400)
            .addAllowedApplication(getPackageName())
            .addAddress("192.0.2.1",32).addAddress("2001:db8:5::1",128)
            .addRoute("0.0.0.0",0).addRoute("::",0).addDnsServer("192.0.2.53");
        int complete = 0;
        int[] totals = new int[Fixtures.TYPES.length];
        String country = "检测中";
        try(ParcelFileDescriptor tun=config.establish()){
            if(tun==null) throw new IOException("No TUN");
            Network net = waitForRoutes();
            for(int seq=1;seq<=rounds && !stopped;seq++){
                long started = SystemClock.elapsedRealtime();
                Fixtures fixture = new Fixtures(seq,net,channel);
                StringBuilder flags = new StringBuilder();
                List<Future<Boolean>> tests = new ArrayList<>();
                try {
                    for (String type:Fixtures.TYPES) tests.add(clients.submit(() -> fixture.runClient(type)));
                    pump(tun,fixture,tests,started+10500);
                    for (int i=0;i<tests.size();i++) {
                        boolean ok=false;
                        try { ok=tests.get(i).isDone() && tests.get(i).get(); }
                        catch(ExecutionException ignored) { /* retain per-protocol failure */ }
                        flags.append(ok?'1':'0');
                        if(ok) totals[i]++;
                    }
                } finally {
                    fixture.end();
                    for(Future<Boolean> task:tests) task.cancel(true);
                }
                if(stopped) throw new InterruptedException();
                if(flags.toString().equals("11111")) complete++;
                if(!fixture.country().equals("-")) country=fixture.country();
                long elapsed=SystemClock.elapsedRealtime()-started;
                if (checkPort != 0 && (seq == 1 || seq == rounds || seq % 10 == 0)) {
                    long before = SystemClock.elapsedRealtime();
                    String deviceCountry = deviceCheck(checkPort);
                    channel.request(seq, "H" + deviceCountry + "-" + (SystemClock.elapsedRealtime()-before));
                }
                Log.i(TAG,"SAMPLE "+channel.run+" "+seq+" "+flags+" "+elapsed+" "+channel.reconnects);
                channel.request(seq,"S"+flags+"-"+elapsed+"-"+channel.reconnects);
                Dashboard.update("已完成 "+seq+" / "+rounds, summary(complete,seq,totals,country),false);
                if(seq<rounds) Thread.sleep(900);
            }
            if(stopped) throw new InterruptedException();
            // Closing the TUN can revoke this service. Finish the exchange first.
            channel.request(rounds,"DONE");
        }
        return summary(complete,rounds,totals,country);
    }

    // A separate TLS measurement over the already mapped HTTP proxy, outside the synthetic exchanges.
    private String deviceCheck(int checkPort) {
        if (!(checkPort >= 17900 && checkPort <= 17999 || checkPort >= 27900 && checkPort <= 27999)) return "XX";
        javax.net.ssl.HttpsURLConnection connection = null;
        try {
            java.net.Proxy proxy = new java.net.Proxy(java.net.Proxy.Type.HTTP,
                new InetSocketAddress("127.0.0.1", checkPort));
            connection = (javax.net.ssl.HttpsURLConnection)new URL("https://ipinfo.io/country").openConnection(proxy);
            connection.setInstanceFollowRedirects(false);
            connection.setUseCaches(false);
            connection.setConnectTimeout(3500);
            connection.setReadTimeout(4500);
            connection.setRequestProperty("Connection", "close");
            if(connection.getResponseCode() != 200) return "XX";
            try(BufferedReader body = new BufferedReader(new InputStreamReader(connection.getInputStream(), StandardCharsets.US_ASCII))) {
                String value = body.readLine();
                if(value != null && value.trim().matches("[A-Z]{2}")) return value.trim();
            }
        } catch(IOException ignored) {
            // Record failure independently. Never retry via a different network.
        } finally {
            if(connection != null) connection.disconnect();
        }
        return "XX";
    }

    private String summary(int passed,int count,int[] t,String country) {
        return "整轮通过   "+passed+" / "+count+"\n\nTCP    IPv4 "+t[0]+"    IPv6 "+t[1]
            +"\nUDP   IPv4 "+t[2]+"    IPv6 "+t[3]+"\nDNS    本地应答 "+t[4]
            +"\n\n代理池 HTTPS 抽检   "+country+"\n测试通道重连   "+channel.reconnects;
    }

    private Network waitForRoutes() throws Exception {
        ConnectivityManager cm = getSystemService(ConnectivityManager.class);
        long start=SystemClock.elapsedRealtime();
        for(int attempt=1;attempt<=70 && !stopped;attempt++) {
            Network net=cm.getActiveNetwork();
            NetworkCapabilities caps=cm.getNetworkCapabilities(net);
            LinkProperties link=cm.getLinkProperties(net);
            if(caps!=null && caps.hasTransport(NetworkCapabilities.TRANSPORT_VPN) && link!=null
                && link.getRoutes().stream().filter(RouteInfo::isDefaultRoute).count()>=2
                && hasSource(Fixtures.V4,"192.0.2.1") && hasSource(Fixtures.V6,"2001:db8:5::1")) {
                Log.i(TAG,"READY "+channel.run+" "+link.getInterfaceName()+" "+(SystemClock.elapsedRealtime()-start));
                return net;
            }
            Thread.sleep(80);
        }
        throw new SocketTimeoutException("TUN");
    }
    private boolean hasSource(String dest,String source) {
        try(DatagramSocket socket=new DatagramSocket()){
            socket.connect(InetAddress.getByName(dest),41414);
            return socket.getLocalAddress().equals(InetAddress.getByName(source));
        } catch(IOException e) {return false;}
    }
    private void pump(ParcelFileDescriptor tun,Fixtures f,List<Future<Boolean>> tests,long deadline) throws Exception {
        byte[] packet = new byte[4096];
        while(!stopped && SystemClock.elapsedRealtime()<deadline && !tests.stream().allMatch(Future::isDone)){
            try {
                int size=Os.read(tun.getFileDescriptor(),packet,0,packet.length);
                byte[] reply=f.answer(packet,size);
                if(reply!=null) Os.write(tun.getFileDescriptor(),reply,0,reply.length);
            } catch(ErrnoException e){
                if(e.errno!=OsConstants.EAGAIN) throw e;
                Thread.sleep(8);
            }
        }
    }

    // Local ADB channel carries a bounded check ID, never the packet contents.
    private final class Channel implements Fixtures.Link {
        private volatile Socket socket;
        private BufferedReader input;
        private String run;
        private int reconnects;
        void close() {
            Socket current=socket;
            if(current!=null) try{current.close();}catch(IOException ignored){}
        }
        public String request(int seq,String type) throws IOException {
            String header = run+" "+seq+" "+type;
            for(int i=0;i<3 && !stopped;i++) {
                try {
                    if(socket==null || socket.isClosed()) {
                        socket=new Socket(java.net.Proxy.NO_PROXY);
                        socket.connect(new InetSocketAddress("127.0.0.1",28079),1200);
                        socket.setSoTimeout(6800);
                        socket.setTcpNoDelay(true);
                        input=new BufferedReader(new InputStreamReader(socket.getInputStream(),StandardCharsets.US_ASCII));
                    }
                    socket.getOutputStream().write(Fixtures.ascii(header+"\n"));
                    String line=input.readLine();
                    if(line==null || !line.startsWith(header+" ")) throw new IOException("Unexpected response");
                    String code=line.substring(header.length()+1);
                    if(!code.matches("-|[A-Z]{2}")) throw new IOException("Invalid status");
                    return code;
                } catch(IOException e){
                    close();
                    if(i==2 || stopped) throw e;
                    reconnects++;
                    SystemClock.sleep(150L*(i+1));
                }
            }
            throw new InterruptedIOException();
        }
    }
}
