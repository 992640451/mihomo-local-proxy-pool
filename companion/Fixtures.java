package org.localprobe.ppmcompanion;

import android.net.DnsResolver;
import android.net.Network;
import android.os.CancellationSignal;
import java.io.*;
import java.net.*;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.concurrent.*;
import java.util.concurrent.atomic.AtomicReference;

/** Five fixed synthetic exchanges. No application payload is forwarded off-device. */
final class Fixtures {
    static final String V4 = "192.0.2.2", V6 = "2001:db8:5::2";
    static final String[] TYPES = {"T4","T6","U4","U6","DNS"};
    private static final int TCP = 41415, UDP = 41414;
    private final byte[] marker;
    private final String name;
    private final InetAddress peer4 = InetAddress.getByName(V4);
    private final InetAddress peer6 = InetAddress.getByName(V6);
    private final Network network;
    private final CancellationSignal cancel = new CancellationSignal();
    private final CompletableFuture<Boolean> dns = new CompletableFuture<>();
    private final AtomicReference<String> result = new AtomicReference<>("-");
    private final int seq;
    private final Link link;

    interface Link { String request(int seq, String type) throws IOException; }

    Fixtures(int seq, Network network, Link link) throws IOException {
        this.seq = seq;
        this.network = network;
        this.link = link;
        marker = ascii("PPM-" + seq + "\n");
        name = "ppm-" + seq + ".invalid";
    }

    static byte[] ascii(String value) { return value.getBytes(StandardCharsets.US_ASCII); }

    boolean runClient(String type) throws Exception {
        if ("DNS".equals(type)) {
            DnsResolver.getInstance().query(network, name, DnsResolver.TYPE_A,
                DnsResolver.FLAG_NO_CACHE_LOOKUP | DnsResolver.FLAG_NO_CACHE_STORE,
                Runnable::run, cancel, new DnsResolver.Callback<java.util.List<InetAddress>>() {
                    public void onAnswer(java.util.List<InetAddress> list, int code) {
                        dns.complete(code == 0 && list.size() == 1 && "192.0.2.42".equals(list.get(0).getHostAddress()));
                    }
                    public void onError(DnsResolver.DnsException exception) { dns.complete(false); }
                });
            return dns.get(9, TimeUnit.SECONDS);
        }
        InetAddress peer = type.endsWith("4") ? peer4 : peer6;
        if (type.startsWith("T")) {
            try (Socket socket = new Socket(java.net.Proxy.NO_PROXY)) {
                socket.connect(new InetSocketAddress(peer, TCP), 8500);
                socket.setSoTimeout(9000);
                socket.getOutputStream().write(marker);
                String line = new BufferedReader(new InputStreamReader(socket.getInputStream(), StandardCharsets.US_ASCII)).readLine();
                return ("ACK-" + seq).equals(line);
            }
        }
        try (DatagramSocket socket = new DatagramSocket()) {
            socket.setSoTimeout(9000);
            socket.connect(peer, UDP);
            socket.send(new DatagramPacket(marker, marker.length));
            DatagramPacket reply = new DatagramPacket(new byte[64],64);
            socket.receive(reply);
            return Arrays.equals(marker, Arrays.copyOf(reply.getData(), reply.getLength()));
        }
    }

    String country() { return result.get(); }
    void end() { cancel.cancel(); }

    // Only the documentation addresses and test markers above have a response.
    // This is a fixture for one short TCP line, UDP echo, and one DNS A record.
    byte[] answer(byte[] packet, int size) throws IOException {
        if (size < 28) return null;
        boolean ipv4 = packet[0] == 0x45;
        if (!ipv4 && (packet[0] & 0xf0) != 0x60) return null;
        int ip = ipv4 ? 20 : 40;
        if (size < ip + 8) return null;
        int protocol = packet[ipv4 ? 9 : 6] & 255;
        int target = ipv4 ? 16 : 24;
        byte[] dest = Arrays.copyOfRange(packet,target,ip);
        int port = u16(packet,ip+2);
        if (protocol == 17 && port == 53 && ipv4 && Arrays.equals(dest, new byte[]{(byte)192,0,2,53})) {
            return dnsAnswer(packet,size);
        }
        if (!Arrays.equals(dest,(ipv4 ? peer4 : peer6).getAddress())) return null;
        if (protocol == 17 && port == UDP && matches(packet,ip+8,size)) {
            link.request(seq,ipv4 ? "U4":"U6");
            return respond(packet,ip,protocol,marker,0);
        }
        if (protocol != 6 || port != TCP || size < ip+20) return null;
        int header = (packet[ip+12] >>> 4 & 15)*4;
        if (header < 20 || ip+header > size) return null;
        int flags = packet[ip+13] & 255;
        if ((flags & 4) != 0) return null;
        if ((flags & 2) != 0) return respond(packet,ip,protocol,new byte[0],0x12);
        if (!matches(packet,ip+header,size)) return null;
        String country = link.request(seq,ipv4 ? "T4":"T6");
        if (!country.equals("-")) result.set(country);
        return respond(packet,ip,protocol,ascii("ACK-" + seq + "\n"),0x19);
    }

    private byte[] dnsAnswer(byte[] p,int size) throws IOException {
        // IPv4 + UDP + DNS header, then two uncompressed labels and A/IN.
        int q = 40;
        byte[] label = ascii("ppm-" + seq);
        int end = q+1+label.length+9+4;
        if (size < end || u16(p,32)!=1 || p[q]!=label.length
            || !Arrays.equals(label,Arrays.copyOfRange(p,q+1,q+1+label.length))
            || !Arrays.equals(Arrays.copyOfRange(p,end-13,end),new byte[]{7,'i','n','v','a','l','i','d',0,0,1,0,1})) return null;
        link.request(seq,"DNS");
        ByteBuffer data = ByteBuffer.allocate(end-28+16);
        data.putShort((short)u16(p,28)).putShort((short)0x8180).putShort((short)1).putShort((short)1).putInt(0);
        data.put(p,q,end-q);
        data.putShort((short)0xc00c).putShort((short)1).putShort((short)1).putInt(0).putShort((short)4).putInt(0xc000022a);
        return respond(p,20,17,data.array(),0);
    }

    private boolean matches(byte[] bytes,int start,int size) {
        return size-start==marker.length && Arrays.equals(marker,Arrays.copyOfRange(bytes,start,size));
    }
    private static int u16(byte[] b,int i) {return (b[i]&255)*256+(b[i+1]&255);}
    private static int sum(byte[] b,int start,int end) {
        int s=0;
        for(int i=start;i<end;i+=2) s+=(b[i]&255)*256+(i+1<end?b[i+1]&255:0);
        return s;
    }
    private static short checksum(int s) {
        while(s>65535) s=(s&65535)+(s>>>16);
        return (short)~s;
    }
    private static byte[] respond(byte[] req,int ip,int proto,byte[] data,int flags) {
        int length = (proto==6 ? 20:8)+data.length;
        ByteBuffer out=ByteBuffer.allocate(ip+length);
        if (ip==20) {
            out.putInt(0x45000000 | (ip+length)).putInt(0).put((byte)64).put((byte)proto).putShort((short)0);
            out.put(req,16,4).put(req,12,4);
            out.putShort(10,checksum(sum(out.array(),0,20)));
        } else {
            out.putInt(0x60000000).putShort((short)length).put((byte)proto).put((byte)64);
            out.put(req,24,16).put(req,8,16);
        }
        out.put(req,ip+2,2).put(req,ip,2);
        if (proto==6) {
            ByteBuffer input=ByteBuffer.wrap(req);
            boolean syn=(flags&2)!=0;
            out.putInt(syn ? 42000:input.getInt(ip+8));
            out.putInt(input.getInt(ip+4)+(syn ? 1:data.length)); // ACK-n and PPM-n have the same length
            out.putShort((short)(0x5000|flags)).putShort((short)8192).putInt(0);
        } else out.putShort((short)length).putShort((short)0);
        out.put(data);
        int pseudo=sum(out.array(),ip==20?12:8,ip)+proto+length;
        short check=checksum(pseudo+sum(out.array(),ip,ip+length));
        out.putShort(ip+(proto==6?16:6),check==0?(short)0xffff:check);
        return out.array();
    }
}
