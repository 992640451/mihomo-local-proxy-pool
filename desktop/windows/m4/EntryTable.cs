using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
internal static class EntryTable {
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(byte[] data, ref int size, bool sorted, int family, int kind, int reserved);
    static byte[] buffer = new byte[65536];
    // A successful connect alone cannot identify our controller or listeners.
    internal static bool Owns(int pid,int port) {
        int size=65536;
        var table=new byte[size];
        uint status=GetExtendedTcpTable(table,ref size,false,2,3,0);
        if(status==122 && size<=16777216) {
            table=new byte[size];
            status=GetExtendedTcpTable(table,ref size,false,2,3,0);
        }
        if(status!=0) return false;
        for(int i=0;i<BitConverter.ToInt32(table,0);i++) {
            int row=4+i*24;
            if(BitConverter.ToInt32(table,row+20)==pid && BitConverter.ToUInt32(table,row+4)==0x0100007f &&
               table[row+8]*256+table[row+9]==port) return true;
        }
        return false;
    }

    // TCP_TABLE_OWNER_PID_ALL, AF_INET. Only emit target process connections.
    public static string Read(int owner, int client, int[] ports, int activeListener=0) {
        int size = buffer.Length;
        uint code = GetExtendedTcpTable(buffer, ref size, false, 2, 5, 0);
        if (code == 122 && size <= 16777216) {
            buffer = new byte[size + 4096];
            size = buffer.Length;
            code = GetExtendedTcpTable(buffer, ref size, false, 2, 5, 0);
        }
        if (code != 0) throw new InvalidOperationException();
        var matches = new List<string>();
        int count = BitConverter.ToInt32(buffer, 0);
        int external = 0;
        bool listening = false, occupied = false;
        var pairs = new HashSet<int>();
        var peers = new HashSet<int>();
        for (int i = 0; i < count; i++) {
            int offset = 4 + 24 * i;
            int pid = BitConverter.ToInt32(buffer, offset + 20);
            int state = BitConverter.ToInt32(buffer, offset);
            if (state == 2 && activeListener != 0) {
                uint address = BitConverter.ToUInt32(buffer,offset+4);
                if (256*buffer[offset+8]+buffer[offset+9]==activeListener &&
                    (address==0x0100007f || address==0)) {
                    if (pid==owner) listening=true;
                    else occupied=true;
                }
                continue;
            }
            if (pid != owner && pid != client) continue;
            if (state == 5 && buffer[offset + 4] == 127 && buffer[offset + 12] == 127) {
                int a = 256 * buffer[offset + 8] + buffer[offset + 9];
                int b = 256 * buffer[offset + 16] + buffer[offset + 17];
                if (pid == client) peers.Add((b << 16) | a);
                else pairs.Add((a << 16) | b);
            }
            if (pid != owner) continue;
            if (state == 2) return "connected";
            if (state != 5 || buffer[offset + 12] == 127) continue;
            int port = 256 * buffer[offset + 16] + buffer[offset + 17];
            if (activeListener==0 && port > 1023 && ++external > 5) return "burst";
            if (Array.IndexOf(ports, port) < 0) continue;
            int local = 256 * buffer[offset + 8] + buffer[offset + 9];
            matches.Add(local + ":" + port + ":" + new IPAddress(BitConverter.ToUInt32(buffer, offset + 12)));
        }
        if (activeListener!=0 && occupied) return "occupied";
        if (activeListener!=0 && !listening) return "waiting";
        if (!pairs.Overlaps(peers)) return "unmatched";
        return "watching " + String.Join(",", matches);
    }
}
