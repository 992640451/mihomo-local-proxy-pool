using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal interface IAdb : IDisposable
    {
        Device[] Discover();
        string Shell(string serial,string command);
        string Reverse(string serial,string command);
    }

    // Speak the server protocol directly: invoking adb.exe as a CLI can restart
    // another application's shared ADB server on a version mismatch.
    internal sealed partial class Adb : IAdb
    {
        readonly bool readOnly;
#if M5
        internal string DiscoveryError {get;private set;}
#endif
        WorkerJob own;
        int port;
        internal Adb(bool readOnly) { this.readOnly=readOnly; }
        static IEnumerable<string> Candidates()
        {
            string custom=Environment.GetEnvironmentVariable("PPM_ADB_PATH");
            if(!String.IsNullOrWhiteSpace(custom)) { yield return custom; yield break; }
            foreach(string name in new[]{"MuMuNxMain","MuMuPlayer","MuMuManager","adb"})
                foreach(var proc in Process.GetProcessesByName(name))
                {
                    string file=null;
                    using(proc) try { file=proc.MainModule.FileName; } catch {}
                    if(file!=null) yield return Path.Combine(Path.GetDirectoryName(file),"adb.exe");
                }
            foreach(string folder in new[]{Environment.GetEnvironmentVariable("ANDROID_HOME"),Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),@"Android\Sdk")})
                if(!String.IsNullOrEmpty(folder)) yield return Path.Combine(folder,@"platform-tools\adb.exe");
            foreach(string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
                if(Path.IsPathRooted(dir)) yield return Path.Combine(dir,"adb.exe");
        }
        static byte[] Take(Stream input,int length)
        {
            var bytes=new byte[length];
            int n=0;
            while(n<length)
            {
                int size=input.Read(bytes,n,length-n);
                if(size==0) throw new EndOfStreamException();
                n+=size;
            }
            return bytes;
        }
        static string Status(Stream input) { return Encoding.ASCII.GetString(Take(input,4)); }
        static void Send(Stream input,string text)
        {
            var bytes=Encoding.UTF8.GetBytes(text.Length.ToString("X4")+text);
            input.Write(bytes,0,bytes.Length);
            if(Status(input)!="OKAY") throw new IOException();
        }
        string Run(string serial,string command,int timeout=5000,byte[] payload=null)
        {
            using(var socket=new TcpClient())
            {
                socket.ReceiveTimeout=socket.SendTimeout=timeout;
                socket.Connect(IPAddress.Loopback,port);
                using(var stream=socket.GetStream())
                {
                    if(serial!=null) Send(stream,"host:transport:"+serial);
                    Send(stream,command);
                    if(payload!=null) stream.Write(payload,0,payload.Length);
                    if(command.StartsWith("shell:") || command.StartsWith("exec:"))
                    {
                        using(var reader=new StreamReader(stream)) return reader.ReadToEnd().Trim();
                    }
                    string prefix=Status(stream);
                    if(prefix=="OKAY") return "";
                    if(prefix=="FAIL") throw new IOException();
                    return Encoding.UTF8.GetString(Take(stream,Convert.ToInt32(prefix,16)));
                }
            }
        }
        public string Shell(string serial,string command) { return Run(serial,"shell:"+command); }
        public string Reverse(string serial,string command) { return Run(serial,"reverse:"+command); }

        Dictionary<string,string> Instances(string file)
        {
            var names=new Dictionary<string,string>();
            if(file==null || readOnly) return names;
            string manager=Path.Combine(Path.GetDirectoryName(file),"MuMuManager.exe");
            if(!File.Exists(manager)) return names;
            using(var child=Process.Start(new ProcessStartInfo(manager,"info -v all"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8}))
            {
                var output=child.StandardOutput.ReadToEndAsync();
                if(!child.WaitForExit(5000)) { child.Kill(); return names; }
                foreach(var row in Files.Parse(output.Result).Properties().Select(p=>p.Value))
                {
                    if((bool?)row["is_android_started"]!=true || !new[]{"127.0.0.1","localhost"}.Contains((string)row["adb_host_ip"])) continue;
                    int number=(int?)row["adb_port"] ?? 0;
                    if(number<=0 || number>65535) continue;
                    string serial="127.0.0.1:"+number;
                    names[serial]=(string)row["name"];
                    try { Run(null,"host:connect:"+serial); } catch {}
                }
            }
            return names;
        }
        public Device[] Discover()
        {
            var file=Candidates().FirstOrDefault(File.Exists);
#if M5
            var directory=Genymotion.DirectoryPath();
            var errors=new List<string>();
            Device[] instances;
            try { instances=Genymotion.List(directory); }
            catch
            {
                // Keep USB and MuMu available even if GMTool fails.
                instances=new Device[0];
                errors.Add("读取 Genymotion 实例失败，请检查 gmtool admin list 后刷新。");
            }
            if(file==null && directory!=null)
            {
                string bundled=Path.Combine(directory,@"tools\adb.exe");
                if(File.Exists(bundled))file=bundled;
            }
            try
            {
                string bundled;
                instances=instances.Concat(BlueStacks.List(out bundled)).ToArray();
                if(file==null)file=bundled;
            }
            catch {errors.Add("无法读取 BlueStacks 5 实例，请检查安装目录和配置文件。");}
            foreach(var group in instances.Where(d=>d.state=="waiting").GroupBy(d=>d.serial).Where(g=>g.Count()>1))
                foreach(var d in group)d.state="ambiguous";
            DiscoveryError=String.Join("\n",errors);
#endif
            if(own!=null && !EntryTable.Owns(own.ProcessId,29782)) Dispose();
            if(own==null && Session.Listening(5037)) port=5037;
            else if(own==null)
            {
#if M5
                if(instances.Length>0 && (file==null || readOnly))return instances;
#endif
                if(file==null || readOnly) throw new UserError("未找到可用 ADB，请先启动模拟器或安装 Android SDK。");
                if(Session.Listening(29782)) throw new UserError("独立 ADB 端口 29782 已占用。");
                own=new WorkerJob(file,"-P 29782 server nodaemon");
                port=29782;
                for(int i=0;i<30 && !Session.Listening(port);i++) Thread.Sleep(100);
                if(!EntryTable.Owns(own.ProcessId,port)) {Dispose();throw new UserError("私有 ADB 未就绪。");}
            }
            var names=new Dictionary<string,string>();
            try { names=Instances(file); }
            catch {
#if M5
                DiscoveryError=(DiscoveryError+"\n读取 MuMu 实例失败，请检查 MuMuManager。").Trim();
#endif
            }
            var list=new List<Device>();
            var boots=new HashSet<string>();
            string rows=Run(null,"host:devices-l");
#if M5
            var endpoints=instances.Where(d=>d.state=="waiting").ToDictionary(d=>d.serial);
            var known=new HashSet<string>(rows.Split('\n').Select(row=>Regex.Match(row,@"^\S+").Value));
            if(readOnly)
                foreach(var device in instances.Where(d=>d.blueInstance!=null && d.state=="waiting" && !known.Contains(d.serial)))
                {
                    string alias="emulator-"+(Int32.Parse(device.serial.Substring(10))-1);
                    if(known.Contains(alias)){device.serial=alias;endpoints.Add(alias,device);}
                }
            if(!readOnly)
            {
                var missing=endpoints.Keys.Where(s=>!known.Contains(s)).ToArray();
                foreach(var serial in missing)
                    try { Run(null,"host:connect:"+serial); } catch(IOException) {} catch(SocketException) {}
                if(missing.Length!=0)rows=Run(null,"host:devices-l");
            }
            list.AddRange(instances);
#endif
            foreach(string row in rows.Split('\n'))
            {
                var match=Regex.Match(row,@"^(\S+)\s+(device|offline|unauthorized)\b");
                if(!match.Success) continue;
                string serial=match.Groups[1].Value;
                string name=names.ContainsKey(serial)?names[serial]:Regex.Match(row,@"model:(\S+)").Groups[1].Value.Replace('_',' ');
                var d=new Device {id="unavailable:"+serial,name=String.IsNullOrEmpty(name)?serial:name,serial=serial,state=match.Groups[2].Value};
#if M5
                Device instance;
                if(endpoints.TryGetValue(serial,out instance))
                {
                    d=instance;
                    d.state=match.Groups[2].Value;
                    d.verifiedGenymotion=d.Genymotion;
                }
                else if(instances.Any(item=>item.serial==serial && (item.state!="offline" || d.state=="offline")))continue;
#endif
                if(d.state=="device")
                    try
                    {
                        var lines=Shell(serial,"settings get secure android_id; cat /proc/sys/kernel/random/boot_id; getprop ro.build.version.release")
                            .Replace("\r","").Split('\n');
                        if(lines.Length<3 || !Regex.IsMatch(lines[0],"^[a-fA-F0-9]{8,32}$") || lines[1].Length<20)
                        {
#if M5
                            if(instance!=null && lines[0].Contains("Can't find service"))d.state="waiting";
                            else
#endif
                            d.state="ambiguous";
                        }
                        else
                        {
#if M5
                            d.boot=lines[1];
                            if(d.blueInstance!=null)
                            {
                                if(d.id!=BlueStacks.DeviceId(lines[0]))d.state="ambiguous";
                                else d.verifiedBlueStacks=true;
                            }
                            else if(!d.Genymotion)
#endif
                            {
                                if(!boots.Add(lines[1])) continue;
                                d.id=SecretBox.Hex("android:"+lines[0]).Substring(0,24);
#if M5
                                d.mumu=LocalMuMu(serial);
#endif
                            }
                            d.android=lines[2];
                        }
                    }
                    catch { d.state="offline"; }
#if M5
                if(instance!=null)continue;
#endif
                list.Add(d);
            }
#if M5
            // The shared ADB server may also list the same VM as emulator-5554.
            var knownBoots=new HashSet<string>(instances.Where(d=>d.boot!=null).Select(d=>d.boot));
            list.RemoveAll(d=>!d.Genymotion && d.blueInstance==null && knownBoots.Contains(d.boot));
#endif
            foreach(var group in list.GroupBy(d=>d.id).Where(g=>g.Count()>1))
                foreach(var d in group) { d.state="ambiguous"; d.id="ambiguous:"+d.serial; }
            return list.ToArray();
        }
        public void Dispose() { if(own!=null) own.Dispose(); own=null; }
    }

    internal sealed partial class Android : IDisposable
    {
        readonly string path;
        readonly bool readOnly;
        readonly IAdb adb;
        readonly Dictionary<string,Binding> journal;
        sealed class Binding
        {
#if M5
            public string sealedKey,boot;
            [Newtonsoft.Json.JsonIgnore] public bool cancelSent;
            public bool Whole { get { return !String.IsNullOrEmpty(sealedKey); } }
#endif
            public string deviceId,name,phase,previousProxy;
            public int port,devicePort;
            public bool enabled;
            public string Managed { get { return "127.0.0.1:"+devicePort; } }
        }
        internal Android(string path,bool verify,IAdb source=null,SecretBox key=null,string program=null)
        {
            this.path=path;
            readOnly=verify;
            adb=source ?? new Adb(verify);
#if M5
            vault=key;
            root=program;
#endif
            var saved=Files.Read(path)["bindings"];
            journal=saved==null ? new Dictionary<string,Binding>() : saved.ToObject<Dictionary<string,Binding>>();
            foreach(var id in journal.Keys.ToArray()) if(journal[id].phase=="disconnected") journal.Remove(id);
        }
        void Save() { Files.Save(path,new {version=1,bindings=journal}); }
        internal int Count { get { return journal.Count; } }
        internal string Error { get; private set; }
        internal bool Bound(int port) { return journal.Values.Any(b=>b.port==port); }
        internal string[] BoundDevices(HashSet<int> ports)
        {
            return journal.Values.Where(b=>ports.Contains(b.port)).Select(b=>b.deviceId).ToArray();
        }
        static bool Clear(string value) { return value=="" || value==":0" || value=="null"; }
        string Current(Device d) { return adb.Shell(d.serial,"settings get global http_proxy"); }
        string Target(Device d,int port)
        {
            var line=adb.Reverse(d.serial,"list-forward");
            return Regex.Match(line,@"(?:^|\s)tcp:"+port+@"\s+(\S+)").Groups[1].Value;
        }
        void Tunnel(Device d,Binding b)
        {
            adb.Reverse(d.serial,"forward:norebind:tcp:"+b.devicePort+";tcp:"+b.port);
            if(Target(d,b.devicePort)!="tcp:"+b.port) throw new IOException();
        }

        void Restore(Device d,Binding b)
        {
            if(readOnly || d.state!="device") return;
            string value=Current(d), target=Target(d,b.devicePort);
            if(value==b.Managed)
            {
                if(target!="" && target!="tcp:"+b.port) return;
                if(!Clear(b.previousProxy)) return;
                adb.Shell(d.serial,b.previousProxy==":0" ? "settings put global http_proxy :0" :
                    "settings put global http_proxy :0 && settings delete global http_proxy");
                if(!Clear(Current(d))) return;
            }
            if(target=="tcp:"+b.port && Target(d,b.devicePort)==target)
                adb.Reverse(d.serial,"killforward:tcp:"+b.devicePort);
            if(Target(d,b.devicePort)=="tcp:"+b.port) return;
            journal.Remove(b.deviceId);
            Save();
        }
        internal Device[] Scan(bool recovering)
        {
            Error="";
            if(recovering && !readOnly && Count>0)
            {
                foreach(var b in journal.Values) { b.enabled=false; b.phase="disconnecting"; }
                Save();
            }
            var list=new List<Device>();
            try { list.AddRange(adb.Discover()); }
            catch(Exception e) { Error=e is UserError?e.Message:"无法读取设备，请检查模拟器和 USB 调试授权。"; }
#if M5
            if(Error=="" && adb is Adb)Error=((Adb)adb).DiscoveryError;
#endif
            foreach(var d in list.Where(d=>d.state=="device"))
            {
                try
                {
                    Binding b;
                    journal.TryGetValue(d.id,out b);
#if M5
                    if(b!=null && b.Whole)
                    {
                        ScanVpn(d,b);
                        continue;
                    }
#endif
                    if(b!=null && !b.enabled) Restore(d,b);
                    var value=Current(d);
                    d.proxy=Clear(value)?"":Regex.IsMatch(value,@"^127\.0\.0\.1:\d+$")?value:"外部地址";
                    d.state=Clear(value)?"available":"external";
                    if(!journal.TryGetValue(d.id,out b))
                    {
#if M5
                        if(d.CanTunnel && !VpnIdle(d)) d.state="vpnBusy";
#endif
                        continue;
                    }
                    d.port=b.port;
                    string target=Target(d,b.devicePort);
                    if(!readOnly && b.enabled && value==b.Managed && target=="" && Session.Listening(b.port))
                    {
                        Tunnel(d,b);
                        target=Target(d,b.devicePort);
                    }
                    d.state=!b.enabled?"pending":value==b.Managed && target=="tcp:"+b.port?"connected":"conflict";
                }
                catch { d.state="offline"; }
            }
#if M5
            foreach(var id in gateways.Keys.ToArray())
                if(!list.Any(d=>d.id==id && d.state=="connected")) DropGateway(id);
#endif
            foreach(var b in journal.Values)
            {
                var missing=list.FirstOrDefault(d=>d.id==b.deviceId);
                if(missing!=null && missing.port!=0)continue;
                if(missing==null)
                {
                    missing=new Device{id=b.deviceId,name=b.name,state="offline"};
                    list.Add(missing);
                }
                missing.port=b.port;
                if(!b.enabled)missing.state="pending";
#if M5
                if(b.Whole) missing.mode="tun";
#endif
            }
            return list.ToArray();
        }
        internal void Connect(string id,int port)
        {
            if(readOnly || journal.ContainsKey(id)) throw new UserError("请先完成原连接清理，验收模式禁止修改设备。");
            var d=adb.Discover().SingleOrDefault(item=>item.id==id && item.state=="device");
            if(d==null || !Session.Listening(port)) throw new UserError("未找到已授权的唯一设备或可用端口。");
            string old=Current(d);
#if M5
            if(d.CanTunnel && !VpnIdle(d)) throw new UserError("模拟器已有 VPN 或无法确认状态，请先检查原连接。");
#endif
            if(!Clear(old)) throw new UserError("设备已使用外部代理，请先在原应用断开。");
            int number=Enumerable.Range(27900,100).First(p=>Target(d,p)=="");
            var b=new Binding {deviceId=id,name=d.name,port=port,devicePort=number,previousProxy=old,phase="connecting"};
            journal.Add(id,b);
            Save();
            try
            {
                Tunnel(d,b);
                if(Current(d)!=old) throw new IOException();
                adb.Shell(d.serial,"settings put global http_proxy "+b.Managed);
                if(Current(d)!=b.Managed) throw new IOException();
                b.phase="connected";
                b.enabled=true;
                Save();
            }
            catch { b.enabled=false; Restore(d,b); throw new UserError("接入失败，已尝试恢复原代理。"); }
        }
        internal void Disconnect(string id)
        {
            if(readOnly || !journal.ContainsKey(id)) throw new UserError("没有可断开的设备。");
            journal[id].enabled=false;
            journal[id].phase="disconnecting";
            Save();
        }
        public void Dispose()
        {
            try { if(!readOnly && Count>0) Scan(true); }
            catch { /* the previous durable record remains authoritative */ }
            finally {
#if M5
                foreach(var id in gateways.Keys.ToArray()) DropGateway(id);
#endif
                adb.Dispose();
            }
        }
    }
}
