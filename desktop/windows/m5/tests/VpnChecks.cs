using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace ProxyPortManager
{
    internal sealed class MockLink:IGateway
    {
        public int Forward {get;set;}
        public bool Alive {get;set;}
        public void Dispose(){Alive=false;}
    }
    internal sealed class MockMuMu:IAdb,ITunnelAdb
    {
        const string Serial="127.0.0.1:16384";
        internal bool vpnBusy,offline,denied,failCheck,failLink,oldApp,installed,changed;
        internal int installs,starts,stops,links;
        internal string active="",boot="boot-a";
        internal string vpnDump,connectivity="";
        internal bool prompt;
        internal string pendingKey;
        internal int settingsOpened;
        internal Device instance;
        internal Dictionary<int,string> forwards=new Dictionary<int,string>{{50001,"localabstract:ppm.tun.ffffffffffffffff"}};
        internal MockLink worker;
        public Device[] Discover()
        {
            if(offline)return new Device[0];
            return new[]{instance==null?new Device{id="qa",mumu=true,android="12",serial=Serial,state="device",boot=boot}:
                new Device{id=instance.id,serial=instance.serial,state=instance.state,boot=boot,verifiedGenymotion=instance.verifiedGenymotion,
                    android=instance.android,blueInstance=instance.blueInstance,verifiedBlueStacks=instance.verifiedBlueStacks}};
        }
        public string Shell(string serial,string command)
        {
            if(command=="settings get global http_proxy")return ":0";
            if(command=="dumpsys vpn_management")return vpnDump ?? "Active vpn type: "+(vpnBusy||active!=""?"1":"-1");
            if(command=="dumpsys connectivity")return connectivity;
            if(command=="dumpsys activity activities")return "ACTIVITY MANAGER ACTIVITIES\n"+(prompt?"org.localprobe.ppmcompanion/.TunnelControl":"");
            if(command=="am start -a android.settings.VPN_SETTINGS"){settingsOpened++;return "Starting";}
            if(command.StartsWith("dumpsys activity service"))return active==""?"":"PPM_TUN="+active.Substring(0,16);
            if(command.StartsWith("pm list packages"))return installed?
                "package:org.localprobe.ppmcompanion versionCode:"+(oldApp?"1":"2")+"\npackage:org.localprobe.pathcheck versionCode:1":"";
            if(command.StartsWith("cmd package resolve-activity"))return installed?"org.localprobe.ppmcompanion/.TunnelControl":"";
            if(command.StartsWith("pm list instrumentation"))return failCheck?"":"instrumentation:org.localprobe.pathcheck/.PathCheck";
            if(command.StartsWith("am start -n "))
            {
                string key=command.Substring(command.IndexOf("--es key ")+9,64);
                if(command.EndsWith("--ez stop true")){
                    NativeChecks.Assert(command.Contains("-f 0x18000000"));
                    stops++;if(active==key)active="";
                }
                else if(prompt){starts++;pendingKey=key;}
                else {starts++;if(denied)throw new IOException();active=key;}
                return "Starting";
            }
            throw new InvalidOperationException();
        }
        public string Reverse(string s,string c){throw new InvalidOperationException();}
        public string ListForwards(){return String.Join("\n",forwards.Select(k=>(instance==null?Serial:instance.serial)+" tcp:"+k.Key+" "+k.Value));}
        public int Forward(string s,string target){links++;forwards.Add(50001+links,target);return 50001+links;}
        public void Remove(string s,int p){NativeChecks.Assert(p!=50001);forwards.Remove(p);}
        public string Probe(string s)
        {
            if(changed)active=new string('f',64);
            return "INSTRUMENTATION_RESULT: ppm_vpn=yes\nINSTRUMENTATION_RESULT: ppm_https=JP\n"+
                "INSTRUMENTATION_RESULT: ppm_socket=JP\nINSTRUMENTATION_RESULT: ppm_udp4=ok\nINSTRUMENTATION_CODE: -1";
        }
        public void Install(string s,string file,bool replace)
        {
            if(file.EndsWith("ppm-lab.apk")){NativeChecks.Assert(replace==oldApp);installed=true;oldApp=false;}
            installs++;
        }
        public void Dispose(){}
    }

    internal static class VpnChecks
    {
        internal static int GatewayProcess(string dir)
        {
            string[] fields=Console.ReadLine().Split(' ');
            try
            {
                using(var gateway=new Gateway(dir,Int32.Parse(fields[0]),Int32.Parse(fields[1]),fields[2]))
                {
                    Console.WriteLine("ready");
                    Console.Out.Flush();
                    while(gateway.Alive)Thread.Sleep(40);
                }
                return 0;
            }
            catch(UserError){return 2;}
        }
        static void ExpectFailure(Action action)
        {
            try {action();}
            catch(UserError){return;}
            catch(IOException){return;}
            throw new InvalidOperationException("Expected rejection");
        }
        internal static void Run(string folder,string dir)
        {
            Action<bool> check=NativeChecks.Assert;
            var adb=new MockMuMu();
            var vault=new SecretBox(SecretBox.Token());
            string path=Path.Combine(folder,"vpn.json");
            Func<Android> open=()=>{
                var android=new Android(path,false,adb,vault,dir);
                android.PoolReady=p=>p==29688;
                android.OpenGateway=(r,f,p,k)=>{
                if(adb.failLink)throw new IOException();
                    check(p==29688 && k==adb.active);
                    return adb.worker=new MockLink{Forward=f,Alive=true};
                };
                return android;
            };
            var manager=open();
            Action connect=()=>manager.ConnectVpn("qa",29688);
            Func<string> status=()=>manager.Scan(false).Single().state;
            adb.vpnBusy=true;
            check(status()=="vpnBusy");
            ExpectFailure(connect);
            ExpectFailure(()=>manager.ConnectVpn("qa",17903));
            check(adb.installs==0 && adb.starts==0);
            adb.vpnBusy=false;
            adb.denied=true;
            ExpectFailure(connect);
            check(adb.installs==2 && manager.Count==0);
            adb.denied=false;
            adb.oldApp=true;
            adb.failLink=true;
            ExpectFailure(connect);
            check(adb.installs==3 && adb.active=="" && adb.forwards.Count==1 && manager.Count==0);
            adb.failLink=false;
            adb.failCheck=true;
            check(manager.ConnectVpn("qa",29688).Contains("未就绪"));
            check(status()=="connected" && !File.ReadAllText(path).Contains(adb.active));
            ExpectFailure(()=>manager.VerifyVpn("qa"));
            adb.failCheck=false;
            string result=manager.VerifyVpn("qa");
            check(result.Contains("HTTPS JP") && result.Contains("UDP4 通过") && result.Contains("DNS 未确认"));
            var first=adb.worker;
            adb.forwards.Remove(first.Forward);
            check(status()=="connected" && !first.Alive && adb.worker.Alive);
            int attempts=adb.starts;
            adb.worker.Dispose();
            check(status()=="connected" && adb.starts==attempts && adb.worker.Alive);
            adb.active="";
            check(status()=="conflict" && adb.starts==attempts && !adb.worker.Alive);
            adb.boot="boot-b";
            check(status()=="connected" && adb.starts==attempts+1 && adb.installs==3);
            adb.changed=true;
            ExpectFailure(()=>manager.VerifyVpn("qa"));
            int stops=adb.stops;
            check(status()=="conflict" && !adb.worker.Alive);
            manager.Disconnect("qa");
            check(status()=="vpnBusy" && adb.stops==stops && adb.forwards.Count==1);
            adb.changed=false;
            adb.active="";
            connect();
            adb.offline=true;
            check(status()=="offline" && !adb.worker.Alive);
            manager.Dispose();
            manager=open();
            check(manager.Scan(true).Single().state=="pending");
            adb.offline=false;
            check(status()=="available" && adb.active=="" && manager.Count==0 && adb.forwards.Count==1);
            connect();
            adb.worker.Dispose();
            manager=open();
            check(manager.Scan(true).Single().state=="available" && adb.active=="" && manager.Count==0);
            connect();
            manager.Dispose();
            check(adb.active=="" && adb.forwards.Count==1 && !adb.worker.Alive);
            using(var cancelled=open()){
                adb.prompt=true;
                bool dismissed=false;
                cancelled.ConsentChanged=wait=>{
                    if(wait==null)dismissed=true;
                    else {check(wait.Remaining>60);wait.Cancel();}
                };
                ExpectFailure(()=>cancelled.ConnectVpn("qa",29688));
                check(dismissed && cancelled.Count==1 && cancelled.Scan(false).Single().state=="pending");
                // A delayed grant must still be cleaned up using the saved binding.
                adb.prompt=false;
                adb.active=adb.pendingKey;
                check(cancelled.Scan(false).Single().state=="available" && cancelled.Count==0 && adb.active=="");
                ExpectFailure(()=>cancelled.OpenVpnSettings("qa"));
                adb.active=new string('f',64);
                check(cancelled.Scan(false).Single().vpnIssue=="ppm");
                cancelled.OpenVpnSettings("qa");
                check(adb.settingsOpened==1 && adb.active!="" && adb.forwards.Count==1);
                adb.active="";
                adb.vpnBusy=true;
                check(cancelled.Scan(false).Single().vpnIssue=="active");
                ExpectFailure(()=>cancelled.OpenVpnSettings("qa"));
                adb.vpnBusy=false;
            }
            Console.WriteLine("PASS VPN consent cancellation, late grant recovery, unbound PPM and external VPN isolation");
            Console.WriteLine("PASS M5 VPN conflict, consent failure, APK install/update, handshake failure, redaction, path checks, ADB restart, worker exit, reboot, external takeover, crash, offline cleanup");
            GenymotionChecks(open,adb);
            LegacyVpnChecks(open,adb);
            BlueStacksChecks(open,adb);
        }
        static void LegacyVpnChecks(Func<Android> open,MockMuMu adb)
        {
            int assertion=0;
            Action<bool> check=pass=>{assertion++;if(!pass)throw new InvalidOperationException("Legacy VPN assertion "+assertion);};
            const string dump="VPNs:\r\n  0: [Legacy VPN]\r\n";
            const string network="  NetworkAgentInfo{network{100} nc{[ Transports: WIFI Capabilities: INTERNET&NOT_VPN&VALIDATED]}}\r\n";
            const string connected="Current Networks:\r\n"+network+"Status for known UIDs:\r\n";
            check(Android.LegacyVpnIdle(dump,connected));
            check(Android.LegacyVpnIdle(dump.Replace("[Legacy VPN]","org.localprobe.ppmcompanion"),connected));
            check(Android.LegacyVpnIdle(dump,connected.Replace("Status for", "    Requests: LISTEN:1\n      NetworkRequest [ Transports: VPN ]\nStatus for")));
            check(Android.LegacyVpnIdle(dump+"  10: [Legacy VPN]\r\n",connected+"Network Requests:\n Transports: VPN\n"));
            foreach(string invalid in new[]{"", "Permission Denial", "VPNs:\n  0: com.example.vpn", dump+"Error: unavailable"})
                check(!Android.LegacyVpnIdle(invalid,connected));
            foreach(string invalid in new[]{"", "Permission Denial", "Current Networks:\nStatus for known UIDs:\n",
                "Current Networks:\n"+network, connected.Replace("WIFI","VPN"), connected.Replace("WIFI","WIFI|VPN"),
                connected.Replace("NOT_VPN&",""), connected.Replace("NetworkAgentInfo", "UnknownNetwork"),
                "Current Networks:\n"+network+network.Replace("WIFI","VPN")+"Status for known UIDs:\n"})
                check(!Android.LegacyVpnIdle(dump,invalid));
            adb.instance=new Device{id="genymotion:legacy",serial="127.0.0.1:6555",state="device",android="13",verifiedGenymotion=true};
            adb.vpnDump=dump;adb.connectivity=connected;
            using(var manager=open())
            {
                check(manager.Scan(false).Single().state=="available");
                adb.connectivity=connected.Replace("WIFI","VPN");
                check(manager.Scan(false).Single().state=="vpnBusy");
                ExpectFailure(()=>manager.ConnectVpn("genymotion:legacy",29688));
                adb.connectivity="Permission Denial";
                check(manager.Scan(false).Single().vpnIssue=="unknown");
                adb.connectivity=connected;adb.active=new string('f',64);
                check(manager.Scan(false).Single().state=="vpnBusy");
                adb.active="";adb.instance.verifiedGenymotion=false;
                adb.instance.verifiedBlueStacks=true;adb.instance.blueInstance="Tiramisu64";
                check(manager.Scan(false).Single().state=="vpnBusy");
            }
            adb.vpnDump=null;adb.connectivity="";adb.instance=null;
            Console.WriteLine("PASS Genymotion legacy VPN placeholder, active transport, unknown/truncated dump, multi-user and owned-session guards");
        }
        static void BlueStacksChecks(Func<Android> open,MockMuMu adb)
        {
            Action<bool> check=NativeChecks.Assert;
            var lines=new[]{"bst.enable_adb_access=\"1\"","bst.instance.Pie64.display_name=\"巴西测试机\"",
                "bst.instance.Pie64.android_id=\"1234567890abcdef\"","bst.instance.Pie64.adb_port=\"5557\"",
                "bst.instance.Pie64.status.adb_port=\"5555\"","bst.instance.Tiramisu64.android_id=\"abcdef1234567890\"",
                "bst.instance.Tiramisu64.adb_port=\"5565\""};
            var list=BlueStacks.Parse(lines,p=>p==5555);
            var pie=list.Single(d=>d.blueInstance=="Pie64");
            check(list.Length==2 && pie.name=="巴西测试机" && pie.serial=="127.0.0.1:5555" && pie.state=="waiting" &&
                pie.Platform=="BlueStacks" && !pie.LocalEmulator && pie.id==SecretBox.Hex("android:1234567890abcdef").Substring(0,24));
            check(list.Single(d=>d!=pie).state=="offline");
            check(BlueStacks.Parse(lines.Skip(1),p=>true).All(d=>d.state=="adbDisabled"));
            check(BlueStacks.Parse(lines.Select(s=>s.Replace("5565","5555")),p=>true).All(d=>d.state=="ambiguous"));
            check(BlueStacks.Parse(lines.Select(s=>s.Replace("abcdef1234567890","1234567890abcdef")),p=>true).All(d=>d.state=="ambiguous"));
            using(var manager=open()){
                adb.instance=pie;pie.state="device";pie.android="13";
                Action connect=()=>manager.ConnectVpn(pie.id,29688);
                ExpectFailure(connect);
                pie.verifiedBlueStacks=true;pie.android="9";
                check(!pie.CanTunnel && manager.Scan(false).Single().state=="available");
                ExpectFailure(connect);
                var modern=list.Single(d=>d!=pie);
                modern.state="device";modern.android="13";modern.verifiedBlueStacks=true;adb.instance=modern;
                manager.ConnectVpn(modern.id,29688);
                check(manager.VerifyVpn(modern.id).Contains("HTTPS JP"));
                modern.serial="127.0.0.1:5575";
                check(manager.Scan(false).Single().state=="connected");
                manager.Disconnect(modern.id);
                check(manager.Scan(false).Single().state=="available" && manager.Count==0);
            }
            Console.WriteLine("PASS BlueStacks profiles, legacy ID, ownership, duplicates, Android 9 light-only and simulated Android 13 VPN restore");
        }
        static void GenymotionChecks(Func<Android> open,MockMuMu adb)
        {
            Action<bool> check=NativeChecks.Assert;
            const string uuid="117429ac-6a66-4874-b2ee-220f37ddab77";
            Func<string,int,string,object> row=(id,port,state)=>new {uuid=id,adb_serial="127.0.0.1:"+port,
                adb_serial_port=port,state,name="巴西测试机",recipe=new {osimage=new {android_version="15.0.0"}}};
            Func<object[],Device[]> parse=rows=>Genymotion.Parse(Files.Json(new {exit_code=0,instances=rows}),p=>p==6555 || p==6556);
            string other=Guid.NewGuid().ToString();
            var devices=parse(new[]{row(uuid,6555,"on"),row(other,6554,"off")});
            check(devices.Length==2 && devices[0].state=="waiting" && devices[0].android=="15.0.0" &&
                devices[0].Genymotion && !devices[0].LocalEmulator && devices[1].state=="offline");
            check(parse(new[]{row(uuid,1234,"on")}).Single().state=="unverified");
            check(parse(new[]{row(uuid,6555,"on"),row(other,6555,"on")}).All(item=>item.state=="ambiguous"));
            check(parse(new[]{row("bad",6555,"on")}).Length==0);
            try {parse(new[]{row(uuid,6555,"on"),row(uuid,6556,"on")});check(false);}
            catch(InvalidDataException){}
            var d=devices[0];
            adb.instance=d;
            using(var manager=open())
            {
                Action connect=()=>manager.ConnectVpn(d.id,29688);
                d.state="device";
                ExpectFailure(connect);
                d.verifiedGenymotion=true;
                check(d.LocalEmulator && !d.mumu);
                connect();
                check(manager.VerifyVpn(d.id).Contains("HTTPS JP"));
                adb.instance=parse(new[]{row(uuid,6555,"off")}).Single();
                var paused=manager.Scan(false).Single();
                check(paused.port==29688 && paused.state=="offline" && paused.mode=="tun" && !adb.worker.Alive);
                adb.instance=parse(new[]{row(other,6555,"on")}).Single();
                adb.instance.state="device";adb.instance.verifiedGenymotion=true;
                check(manager.Scan(false).Single(x=>x.id==d.id).state=="offline");
                ExpectFailure(()=>manager.VerifyVpn(d.id));
                adb.instance=parse(new[]{row(uuid,6556,"on")}).Single();
                adb.instance.state="device";adb.instance.verifiedGenymotion=true;
                check(manager.Scan(false).Single().state=="connected" && adb.worker.Alive);
                manager.Disconnect(d.id);
                check(manager.Scan(false).Single().state=="available" && manager.Count==0 && adb.active=="");
            }
            Console.WriteLine("PASS Genymotion QEMU ownership, ambiguous endpoints, UUID isolation, offline binding, ADB port change and VPN restore");
        }
    }
}
