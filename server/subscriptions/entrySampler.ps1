# Read-only IPv4 sampler. The launcher supplies numeric ports only.
$ErrorActionPreference = 'Stop'
$parent = Get-Process -Id ([int]$env:PPM_SAMPLER_PARENT)
$ports = [int[]]($env:PPM_SAMPLER_PORTS.Split(','))
Add-Type -TypeDefinition @"
using System;
using System.Collections.Generic;
using System.Net;
using System.Runtime.InteropServices;
public static class EntryTable {
    [DllImport("iphlpapi.dll")]
    static extern uint GetExtendedTcpTable(byte[] data, ref int size, bool sorted, int family, int kind, int reserved);
    static byte[] buffer = new byte[65536];

    // TCP_TABLE_OWNER_PID_ALL, AF_INET. Only emit target process connections.
    public static string Read(int owner, int client, int[] ports) {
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
        var pairs = new HashSet<int>();
        var peers = new HashSet<int>();
        for (int i = 0; i < count; i++) {
            int offset = 4 + 24 * i;
            int pid = BitConverter.ToInt32(buffer, offset + 20);
            if (pid != owner && pid != client) continue;
            int state = BitConverter.ToInt32(buffer, offset);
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
            if (port > 1023 && ++external > 5) return "burst";
            if (Array.IndexOf(ports, port) < 0) continue;
            int local = 256 * buffer[offset + 8] + buffer[offset + 9];
            matches.Add(local + ":" + port + ":" + new IPAddress(BitConverter.ToUInt32(buffer, offset + 12)));
        }
        if (!pairs.Overlaps(peers)) return "unmatched";
        return "watching " + String.Join(",", matches);
    }
}
"@
$nextCheck = 0
$owner = 0
$start = 0
$lastLine = ''
$heartbeat = 0
while (!$parent.HasExited) {
    $now = [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()
    if ($now -ge $nextCheck -or $now -lt $nextCheck - 2500) {
        $nextCheck = $now + 1500
        $clients = @(Get-Process -Name ziyoumao -ErrorAction SilentlyContinue)
        $cores = @(Get-Process -Name ziyoumaoCore -ErrorAction SilentlyContinue)
        $prior = $owner
        $owner = 0
        $mode = 'offline'
        if ($cores.Count -gt 1 -or $clients.Count -gt 1) { $mode = 'ambiguous' }
        elseif ($cores.Count -eq 1 -and $clients.Count -eq 1) {
            $core = $cores[0]
            $mode = 'unmatched'
            # The helper service may own an elevated core. A matching pair of
            # loopback sockets identifies it even without executable-path access.
            if ($prior -ne $core.Id) {
                $created = (Get-CimInstance Win32_Process -Filter "ProcessId=$($core.Id)").CreationDate
                $start = ([DateTimeOffset]$created).ToUnixTimeMilliseconds()
            }
            $owner = $core.Id
        }
    }
    if ($owner) {
        $mode = if ($now - $start -lt 12000) { 'starting' } else { [EntryTable]::Read($owner, $clients[0].Id, $ports) }
    }
    $line = "$owner $start $mode"
    if ($lastLine -ne $line -or $now -ge $heartbeat) {
        [Console]::WriteLine("$now $line")
        $lastLine = $line
        $heartbeat = $now + 1000
    }
    Start-Sleep -Milliseconds $(if ($owner) { 100 } else { 1000 })
}
