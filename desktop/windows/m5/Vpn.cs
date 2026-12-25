using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace ProxyPortManager
{
    // The UI must be able to cancel while the session worker holds its command lock.
    internal sealed class VpnConsent
    {
        readonly Stopwatch elapsed=Stopwatch.StartNew();
        const int Seconds=120;
        int state; // 0 waiting, 1 cancelled, 2 accepted
        internal int Remaining { get { return Math.Max(0,Seconds-(int)elapsed.Elapsed.TotalSeconds); } }
        internal void Cancel() { Interlocked.CompareExchange(ref state,1,0); }
        internal void Check(bool accepted)
        {
            if(Remaining==0)throw new UserError("VPN 授权已超时，请关闭模拟器中的授权窗口后重试。");
            if(Interlocked.CompareExchange(ref state,accepted?2:0,0)==1)
                throw new UserError("已取消接入。如模拟器仍显示 VPN 授权窗口，请点取消。");
        }
    }

    internal sealed partial class Android
    {
        const string Vpn="org.localprobe.ppmcompanion";
        const string Check="org.localprobe.pathcheck";
        readonly SecretBox vault;
        readonly string root;
        readonly Dictionary<string,IGateway> gateways=new Dictionary<string,IGateway>();
        readonly Dictionary<string,string> reports=new Dictionary<string,string>();
        internal Func<int,bool> PoolReady=port=>false;
        internal Action<VpnConsent> ConsentChanged=wait=>{};
        internal Func<string,int,int,string,IGateway> OpenGateway=(dir,forward,port,key)=>new Gateway(dir,forward,port,key);
        ITunnelAdb Transport {get {return (ITunnelAdb)adb;}}
        static void CheckState(bool ok,string message) {if(!ok) throw new UserError(message);}

        string SessionId(Device d)
        {
            string dump=adb.Shell(d.serial,"dumpsys activity service "+Vpn+"/.PoolVpn");
            return Regex.Match(dump,@"\bPPM_TUN=([0-9a-f]{16})\b").Groups[1].Value;
        }
        bool VpnIdle(Device d)
        {
            d.vpnIssue=null;
            string dump=adb.Shell(d.serial,"dumpsys vpn_management");
            var types=Regex.Matches(dump,@"Active vpn type:\s*(-?\d+)\b");
            if(SessionId(d)!="") d.vpnIssue="ppm";
            else if(types.Count>0) {
                if(types.Cast<Match>().Any(m=>m.Groups[1].Value!="-1"))d.vpnIssue="active";
            }else if(d.verifiedGenymotion){
                string networks=adb.Shell(d.serial,"dumpsys connectivity");
                if(!LegacyVpnIdle(dump,networks))
                    d.vpnIssue=Regex.IsMatch(networks,@"(?m)^  NetworkAgentInfo\{.*?\bnc\{\[\s*Transports: [A-Z0-9_| ]*\bVPN\b")?"active":"unknown";
            }else d.vpnIssue="unknown";
            return d.vpnIssue==null;
        }
        internal void OpenVpnSettings(string id)
        {
            CheckState(!readOnly && !journal.ContainsKey(id),"连接记录已变化，请刷新设备。");
            var d=adb.Discover().SingleOrDefault(x=>x.id==id && x.state=="device" && x.CanTunnel);
            CheckState(d!=null && !VpnIdle(d) && d.vpnIssue=="ppm","PPM 通道状态已变化，请刷新设备。");
            string result=adb.Shell(d.serial,"am start -a android.settings.VPN_SETTINGS");
            CheckState(!result.Contains("Error") && !result.Contains("Exception"),"请在模拟器的网络设置中打开 VPN。");
        }
        // Genymotion can retain the prepared package even after a normal disconnect.
        // Require no PPM session and explicit NOT_VPN on every current network.
        internal static bool LegacyVpnIdle(string dump,string connectivity)
        {
            if(!Regex.IsMatch(dump.Trim(),@"\AVPNs:\s*(?:\d+:\s*(?:\[Legacy VPN\]|"+Regex.Escape(Vpn)+@")\s*)+\z"))return false;
            var section=Regex.Match(connectivity,@"(?ms)^Current Networks:\r?\n(?<rows>.*?)(?=^Status for known UIDs:)");
            if(!section.Success)return false;
            // Four-space children are requests/timers, not current network agents.
            var rows=section.Groups["rows"].Value.Split('\n').Where(line=>!line.StartsWith("    "))
                .Select(line=>line.Trim()).Where(line=>line!="").ToArray();
            if(rows.Length==0)return false;
            foreach(string row in rows)
            {
                if(!row.StartsWith("NetworkAgentInfo{") || !row.EndsWith("}"))return false;
                var caps=Regex.Match(row,@"\bnc\{\[\s*Transports:\s*(?<transport>[A-Z0-9_| ]+)\s+Capabilities:\s*(?<flags>[A-Z0-9_&]+)");
                if(!caps.Success || Regex.Split(caps.Groups["transport"].Value.Trim(),@"[| ]+").Contains("VPN") ||
                    !caps.Groups["flags"].Value.Split('&').Contains("NOT_VPN"))return false;
            }
            return true;
        }
        bool Installed(Device d,bool probe)
        {
            string package=probe?Check:Vpn, component=probe?"PathCheck":"TunnelControl";
            string command=probe?"pm list instrumentation "+Check:"cmd package resolve-activity --brief -n "+Vpn+"/.TunnelControl";
            return Regex.Split(adb.Shell(d.serial,command),@"\s+").Select(s=>s.Replace("instrumentation:",""))
                .Any(s=>s==package+"/."+component || s==package+"/"+package+"."+component);
        }
        void PrepareApp(Device d,string[] packages,bool probe)
        {
            string package=probe?Check:Vpn;
            string line=packages.FirstOrDefault(s=>s.Split(' ')[0]=="package:"+package);
            var version=Regex.Match(line ?? "",@"\bversionCode:(\d+)\b");
            if(line==null || (version.Success && Int32.Parse(version.Groups[1].Value)<(probe?1:2)))
            {
                string file=CompanionFiles.Verify(root,probe?"ppm-path-check.apk":"ppm-lab.apk");
                Transport.Install(d.serial,file,line!=null);
            }
            CheckState(Installed(d,probe),"配套应用未就绪，请检查版本和启用状态。");
        }

        static string TargetName(string key) {return "localabstract:ppm.tun."+key.Substring(0,16);}
        int[] Forwards(Device d,string key)
        {
            return Transport.ListForwards().Split('\n').Select(line=>Regex.Split(line.Trim(),@"\s+"))
                .Where(p=>p.Length==3 && p[0]==d.serial && p[2]==TargetName(key) && Regex.IsMatch(p[1],@"^tcp:\d{1,5}$"))
                .Select(p=>Int32.Parse(p[1].Substring(4))).ToArray();
        }
        void RemoveOwned(Device d,string key)
        {
            foreach(int port in Forwards(d,key))
                if(Forwards(d,key).Contains(port)) Transport.Remove(d.serial,port);
        }
        void DropGateway(string id)
        {
            IGateway gateway;
            reports.Remove(id);
            if(!gateways.TryGetValue(id,out gateway)) return;
            gateways.Remove(id);
            gateway.Dispose();
        }
        string Key(Binding b)
        {
            string key=vault.Open(b.sealedKey);
            if(!Regex.IsMatch(key,@"^[a-f0-9]{64}$")) throw new InvalidDataException();
            return key;
        }
        void StartVpn(Device d,string key)
        {
            CheckState(Installed(d,false) && VpnIdle(d) && Clear(Current(d)),"已有 VPN、系统代理或配套应用不可用。");
            string result=adb.Shell(d.serial,"am start -n "+Vpn+"/.TunnelControl --es key "+key);
            CheckState(!result.Contains("Error") && !result.Contains("Exception"),"无法启动整机 VPN，请检查配套应用。");
            var wait=new VpnConsent();
            ConsentChanged(wait);
            try {
                while(true){
                    string current=SessionId(d);
                    CheckState(current=="" || current==key.Substring(0,16),"其他 VPN 会话已接管设备。");
                    wait.Check(current!="");
                    if(current!="")return;
                    Thread.Sleep(400);
                }
            }finally{ConsentChanged(null);}
        }
        void Link(Device d,Binding b,string key)
        {
            CheckState(PoolReady(b.port),"桌面 Mixed 端口不可用，已暂停转发。");
            IGateway existing;
            if(gateways.TryGetValue(d.id,out existing) && existing.Alive && Forwards(d,key).Contains(existing.Forward)) return;
            DropGateway(d.id);
            RemoveOwned(d,key);
            int forward=Transport.Forward(d.serial,TargetName(key));
            try
            {
                CheckState(Forwards(d,key).Contains(forward),"ADB 转发未就绪。");
                gateways.Add(d.id,OpenGateway(root,forward,b.port,key));
                CheckState(SessionId(d)==key.Substring(0,16) && PoolReady(b.port),"连接时设备或代理池发生变化。");
            }
            catch
            {
                DropGateway(d.id);
                RemoveOwned(d,key);
                throw;
            }
        }

        internal string ConnectVpn(string id,int port)
        {
            CheckState(!readOnly && !journal.ContainsKey(id) && port>=29600 && port<=29699 && PoolReady(port),
                "请先断开已有连接，并选择可用的 Mixed 代理池。");
            var d=adb.Discover().SingleOrDefault(x=>x.id==id && x.state=="device" && x.CanTunnel);
            CheckState(d!=null,"整机接入需要已授权且可确认归属的本机模拟器（Android 10 或更高版本）。");
            CheckState(Clear(Current(d)) && VpnIdle(d),"设备已有代理、VPN 或状态未知，请先在原应用中断开。");
            CompanionFiles.Verify(root,"ppm-tun.exe");
            var packages=adb.Shell(d.serial,"pm list packages --user current --show-versioncode org.localprobe")
                .Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
            CheckState(packages.All(line=>line.StartsWith("package:")),"无法检查模拟器应用列表。");
            PrepareApp(d,packages,false);
            bool probe=true;
            try { PrepareApp(d,packages,true); } catch {probe=false;}
            var key=SecretBox.Hex(SecretBox.Token());
            var b=new Binding {deviceId=id,name=d.name,port=port,phase="connecting",boot=d.boot,sealedKey=vault.Seal(key)};
            journal.Add(id,b);
            try
            {
                Save();
                StartVpn(d,key);
                Link(d,b,key);
                b.enabled=true;
                b.phase="connected";
                Save();
            }
            catch
            {
                b.enabled=false;
                try { RestoreVpn(d,b); } catch {DropGateway(d.id);}
                throw;
            }
            return probe?"整机 VPN 已接入，可验证设备出口。":"整机 VPN 已接入，PPM Path Check 未就绪，暂时无法验证出口。";
        }

        void RestoreVpn(Device d,Binding b)
        {
            DropGateway(d.id);
            var key=Key(b);
            string current=SessionId(d);
            RemoveOwned(d,key);
            bool pending=current=="" && Installed(d,false) && b.boot==d.boot;
            if(current==key.Substring(0,16) || (pending && !b.cancelSent))
            {
                // NEW_TASK | MULTIPLE_TASK forces a fresh onCreate even with the
                // system consent dialog on top. The companion checks the full key.
                string output=adb.Shell(d.serial,"am start -n "+Vpn+"/.TunnelControl -f 0x18000000 --es key "+key+" --ez stop true");
                CheckState(!output.Contains("Error") && !output.Contains("Exception") && !output.Contains("Warning"),"无法停止设备 VPN，请重试断开。");
                if(pending)b.cancelSent=true;
                for(int i=0;i<20 && SessionId(d)==key.Substring(0,16);i++) Thread.Sleep(200);
            }
            if(pending){
                // The shell returning is not an acknowledgement. Retain the key
                // until the original activity can no longer receive a late grant.
                string tasks=adb.Shell(d.serial,"dumpsys activity activities");
                CheckState(tasks.Contains("ACTIVITY MANAGER ACTIVITIES") && !tasks.Contains(".TunnelControl"),
                    "请关闭模拟器中的 VPN 授权窗口，客户端会自动完成清理。");
            }
            CheckState(SessionId(d)!=key.Substring(0,16) && Forwards(d,key).Length==0,"设备仍在恢复，请重试断开。");
            journal.Remove(d.id);
            Save();
        }
        void ScanVpn(Device d,Binding b)
        {
            d.port=b.port;
            d.mode="tun";
            d.state=b.enabled?"reconnecting":"pending";
            if(readOnly || !d.CanTunnel) return;
            try
            {
                if(!b.enabled)
                {
                    RestoreVpn(d,b);
                    d.port=0;d.mode=null;
                    d.state=!VpnIdle(d)?"vpnBusy":Clear(Current(d))?"available":"external";
                    return;
                }
                var key=Key(b);
                var current=SessionId(d);
                if(current==""
                    && b.boot!=d.boot && VpnIdle(d) && Clear(Current(d)) && PoolReady(b.port))
                {
                    // Retry once on a new boot. Do not fight a user who disabled
                    // VPN on the same boot, and never silently reinstall APKs.
                    b.boot=d.boot;
                    Save();
                    try {StartVpn(d,key);}
                    catch
                    {
                        b.enabled=false;
                        b.phase="disconnecting";
                        Save();
                        throw;
                    }
                    current=SessionId(d);
                }
                if(current!=key.Substring(0,16) || !Clear(Current(d)))
                {
                    d.state="conflict";
                    d.detail="VPN 已关闭、被替换或设备代理已改变，请断开旧记录后重新接入。";
                    return;
                }
                Link(d,b,key);
                d.state="connected";
                reports.TryGetValue(d.id,out d.check);
            }
            catch(Exception e)
            {
                d.detail=e is UserError?e.Message:"检查设备通道失败，请确认 ADB 在线。";
            }
        }

        internal void ClearVpnReport(string id) { reports.Remove(id); }

        internal string VerifyVpn(string id)
        {
            Binding b;
            IGateway gateway;
            if(readOnly || !journal.TryGetValue(id,out b) || !b.Whole || !b.enabled)
                throw new UserError("请先连接整机 VPN。");
            var d=adb.Discover().SingleOrDefault(x=>x.id==id && x.state=="device" && x.CanTunnel);
            string key=Key(b);
            reports.Remove(id);
            if(d==null || !Installed(d,true) || !gateways.TryGetValue(id,out gateway) || !gateway.Alive ||
                SessionId(d)!=key.Substring(0,16) || !Forwards(d,key).Contains(gateway.Forward) ||
                !Clear(Current(d)) || !PoolReady(b.port))
                throw new UserError("请检查 VPN、ADB 转发和 PPM Path Check。");
            string output=Transport.Probe(d.serial).Replace("\r","");
            CheckState(gateway.Alive && PoolReady(b.port) && SessionId(d)==key.Substring(0,16) &&
                Forwards(d,key).Contains(gateway.Forward) && Clear(Current(d)),"检测期间代理连接发生变化，请重新验证。");
            Func<string,string> field=name=>Regex.Match(output,@"(?m)^INSTRUMENTATION_RESULT: ppm_"+name+@"=([a-zA-Z]+)$").Groups[1].Value;
            CheckState(Regex.IsMatch(output,@"(?m)^INSTRUMENTATION_CODE: -1\s*$") && field("vpn")=="yes","未确认普通应用使用 VPN。");
            Func<string,string> region=name=>Regex.IsMatch(field(name),"^[A-Z]{2}$")?field(name):"未确认";
            string summary="HTTPS "+region("https")+" · TCP "+region("socket");
            foreach(string name in new[]{"dns","dns6","stun","udp4","udp6"})
                summary+=" · "+name.ToUpperInvariant()+" "+(field(name)=="ok"?"通过":"未确认");
            reports[id]=DateTime.Now.ToString("HH:mm:ss")+"  "+summary;
            return summary;
        }
    }
}
