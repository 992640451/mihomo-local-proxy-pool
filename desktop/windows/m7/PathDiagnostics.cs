using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        object PathDiagnostics(JObject input)
        {
            int port=(int)input["port"];
            var p=Pools().SingleOrDefault(item=>item.port==port);
            Require(p!=null && p.protocol!="SOCKS5" && CanProbe(p) && CoreAlive() && EntryTable.Owns(process.Id,port),
                "请选择当前桌面版已接入的 HTTP 或 Mixed 代理池。");
            return devices.DiagnosePaths((string)input["id"],port,(bool)input["lab"],
                ()=> (string)QueryExit(port,false,4800)["country_code"]);
        }
    }

    internal sealed partial class Adb
    {
        internal string ReadDiagnostic(string serial,string command,int timeout)
        {
            if(readOnly)throw new UserError("验收模式不执行设备诊断。");
            return Run(serial,"exec:"+command,timeout);
        }
    }

    internal sealed partial class Android
    {
        sealed class PathSample {internal IPAddress ip;internal string code;}
        PathSample ReadExit(Device device,int local)
        {
            // Same fixed endpoint for both routes. Keep IPs local to this comparison.
            string peer=local==0?"ipwho.is 80":"127.0.0.1 "+local;
            string request="GET "+(local==0?"":"http://ipwho.is")+@"/?fields=ip,country_code HTTP/1.0\r\nHost: ipwho.is\r\nConnection: close\r\n\r\n";
            try{
                string response=((Adb)adb).ReadDiagnostic(device.serial,"printf '"+request+"' | toybox nc -w 5 -W 9 "+peer,15500).Replace("\r","");
                int boundary=response.IndexOf("\n\n",StringComparison.Ordinal);
                if(boundary<0 || !Regex.IsMatch(response,@"^HTTP/1\.[01] 200\b"))return null;
                var json=Files.Parse(response.Substring(boundary+2));
                IPAddress ip;
                string code=(string)json["country_code"];
                if(!IPAddress.TryParse((string)json["ip"],out ip) || !Regex.IsMatch(code??"","^[A-Z]{2}$"))return null;
                return new PathSample{ip=ip,code=code};
            }catch{return null;}
        }
        void CheckLight(Device device,Binding binding)
        {
            CheckState(Current(device)==(binding.phase=="diagnostic"?binding.previousProxy:binding.Managed) && Target(device,binding.devicePort)=="tcp:"+binding.port,
                "设备代理或 ADB 映射已变化，请检查当前接入的代理池。");
        }
        internal object DiagnosePaths(string id,int port,bool lab,Func<string> probe)
        {
            Binding binding;
            CheckState(!readOnly && adb is Adb,"当前无法执行设备诊断。");
            var device=adb.Discover().SingleOrDefault(d=>d.id==id && d.state=="device");
            CheckState(device!=null,"设备离线或未授权。");
            if(journal.TryGetValue(id,out binding)){
                CheckState(!binding.Whole && binding.enabled && binding.port==port && binding.phase=="connected","请检查当前轻量连接。");
                return ComparePaths(device,binding,lab,probe);
            }
            string previous=Current(device);
            CheckState(Clear(previous) && (!device.CanTunnel || VpnIdle(device)),"设备已有代理或 VPN，请检查连接。");
            int number=Enumerable.Range(27900,100).FirstOrDefault(n=>Target(device,n)=="");
            CheckState(number!=0,"没有空闲的设备诊断端口。");
            binding=new Binding{phase="diagnostic",devicePort=number,port=port,previousProxy=previous};
            adb.Reverse(device.serial,"forward:norebind:tcp:"+number+";tcp:"+port);
            try{return ComparePaths(device,binding,lab,probe);}
            finally{
                if(Target(device,number)=="tcp:"+port)adb.Reverse(device.serial,"killforward:tcp:"+number);
                CheckState(Target(device,number)!="tcp:"+port,"未能清理临时 ADB 映射，请检查端口 "+number+"。");
            }
        }
        object ComparePaths(Device device,Binding binding,bool lab,Func<string> probe)
        {
            CheckLight(device,binding);
            if(lab)return RunLab(device,binding,probe);
            var ordinary=ReadExit(device,0);
            var proxied=ReadExit(device,binding.devicePort);
            string https="",socket="",vpn="";
            if(device.CanTunnel){
                try{
                    string response=!Installed(device,true)?"":((Adb)adb).ReadDiagnostic(device.serial,"am instrument -w -r "+Check+"/.PathCheck",18000).Replace("\r","");
                    if(Regex.IsMatch(response,@"(?m)^INSTRUMENTATION_CODE: -1\s*$")){
                        Func<string,string> field=key=>Regex.Match(response,@"(?m)^INSTRUMENTATION_RESULT: ppm_"+key+@"=([A-Z]{2}|yes|no)$").Groups[1].Value;
                        https=field("https");socket=field("socket");vpn=field("vpn");
                    }
                }catch(IOException){}
            }
            CheckLight(device,binding);
            return new {ordinary=ordinary==null?"":ordinary.code,proxied=proxied==null?"":proxied.code,https,socket,vpn,
                comparison=ordinary==null || proxied==null?"unknown":ordinary.ip.Equals(proxied.ip)?"same":"different"};
        }

        object RunLab(Device device,Binding binding,Func<string> probe)
        {
            const int channel=28079;
            CheckState(device.CanTunnel && VpnIdle(device),"自检需要没有其他 VPN 的本机模拟器（Android 10 或更高版本）。");
            if(!Installed(device,false)){
                var packages=adb.Shell(device.serial,"pm list packages --user current --show-versioncode org.localprobe")
                    .Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                CheckState(packages.All(line=>line.StartsWith("package:")),"无法检查模拟器应用列表。");
                PrepareApp(device,packages,false);
            }
            CheckState(Target(device,channel)=="","设备诊断端口已占用。");
            var lab=new LabSession();
            var server=new TcpListener(IPAddress.Loopback,0);
            server.Start(2);
            string host="tcp:"+((IPEndPoint)server.LocalEndpoint).Port;
            bool mapped=false,clean=false;
            try{
                adb.Reverse(device.serial,"forward:norebind:tcp:"+channel+";"+host);
                mapped=true;
                CheckState(Target(device,channel)==host,"无法确认自检通道。");
                CheckLight(device,binding);
                adb.Shell(device.serial,"am start -n "+Vpn+"/.Dashboard --es run "+lab.key+" --ei rounds 6 --ei checkPort "+binding.devicePort);
                lab.Serve(server,probe);
                Thread.Sleep(500);
            }finally{
                try{
                    if(mapped && Target(device,channel)==host)adb.Reverse(device.serial,"killforward:tcp:"+channel);
                    for(int i=0;i<8 && !VpnIdle(device);i++)Thread.Sleep(250);
                    clean=Target(device,channel)=="" && VpnIdle(device);
                    CheckLight(device,binding);
                }catch{clean=false;}
                finally{server.Stop();}
                if(!clean)throw new UserError("无法确认临时通道已清理，请检查模拟器 VPN、代理及 ADB 映射。");
            }
            return lab.Report();
        }

        // Matches the six rounds of companion/session.mjs. Only the diagnostic channel is interrupted.
        sealed class LabSession
        {
            internal readonly string key=SecretBox.Hex(SecretBox.Token()).Substring(0,24).ToLowerInvariant();
            readonly string[] types={"T4","T6","U4","U6","DNS"};
            readonly HashSet<string> seen=new HashSet<string>();
            readonly HashSet<int> dropped=new HashSet<int>(),recovered=new HashSet<int>(),deviceChecks=new HashSet<int>();
            readonly Dictionary<string,string> replies=new Dictionary<string,string>();
            readonly List<string> hostCodes=new List<string>(),deviceCodes=new List<string>();
            readonly Stopwatch clock=Stopwatch.StartNew();
            int samples,passed;
            bool ready,done;
            long last;

            internal string Reply(string line,Func<string> probe)
            {
                string cached;
                if(replies.TryGetValue(line,out cached))return cached;
                var parts=line.Split(' ');
                int seq;
                if(parts.Length!=3 || parts[0]!=key || !Int32.TryParse(parts[1],out seq) || seq<0 || seq>6)return null;
                string kind=parts[2],answer="-";
                if(seq==0 && kind=="START"){ready=true;last=clock.ElapsedMilliseconds;}
                else if(!ready)return null;
                else if(seq==6 && samples==6 && kind=="DONE")done=true;
                else if(seq!=samples+1)return null;
                else if(types.Contains(kind)){
                    if(kind=="U4" && (seq==2 || seq==4)){
                        if(dropped.Add(seq))return null;
                        recovered.Add(seq);
                    }
                    seen.Add(kind);
                    if(kind=="T4" && (seq==1 || seq==6)){
                        try{answer=probe();}catch{answer="XX";}
                        if(!Regex.IsMatch(answer??"","^[A-Z]{2}$"))answer="XX";
                        if(answer!="XX")hostCodes.Add(answer);
                    }
                }else if(Regex.IsMatch(kind,@"^H[A-Z]{2}-\d{1,6}$") && (seq==1 || seq==6) && deviceChecks.Add(seq)){
                    string code=kind.Substring(1,2);
                    if(code!="XX")deviceCodes.Add(code);
                }else if(Regex.IsMatch(kind,@"^S[01]{5}-\d{1,6}-\d{1,4}$")){
                    for(int i=0;i<5;i++)if(kind[i+1]=='1' && !seen.Contains(types[i]))return null;
                    if(kind.StartsWith("S11111-"))passed++;
                    samples++;seen.Clear();last=clock.ElapsedMilliseconds;
                }else return null;
                return replies[line]=answer;
            }
            bool InTime(){return clock.ElapsedMilliseconds<90000 && clock.ElapsedMilliseconds-last<(ready?35000:40000);}
            internal void Serve(TcpListener server,Func<string> probe)
            {
                while(!done && InTime()){
                    if(!server.Pending()){Thread.Sleep(25);continue;}
                    using(var client=server.AcceptTcpClient()){
                        client.NoDelay=true;client.ReceiveTimeout=ready?15000:2500;client.SendTimeout=2000;
                        var stream=client.GetStream();
                        try{
                            while(!done && InTime()){
                                var line=new StringBuilder();
                                int b;
                                while((b=stream.ReadByte())>=0 && b!=10 && line.Length<96)line.Append((char)b);
                                if(b!=10 || line.Length>=96)break;
                                string answer=Reply(line.ToString(),probe);
                                if(answer==null)break;
                                var bytes=Encoding.ASCII.GetBytes(line+" "+answer+"\n");
                                stream.Write(bytes,0,bytes.Length);
                            }
                        }catch(IOException){}
                    }
                }
                CheckState(done,"P1 自检未完成，请保持 PPM Network Lab 在前台并确认 VPN 授权。");
            }
            internal object Report()
            {
                return new {passed,recovered=recovered.Count,hostCodes,deviceCodes,
                    ok=passed==6 && recovered.Count==2 && hostCodes.Count==2 && deviceCodes.Count==2,
                    elapsed=clock.ElapsedMilliseconds};
            }
        }
    }
}
