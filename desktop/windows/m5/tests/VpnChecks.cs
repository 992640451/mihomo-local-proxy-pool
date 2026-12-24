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
        internal Device instance;
        internal Dictionary<int,string> forwards=new Dictionary<int,string>{{50001,"localabstract:ppm.tun.ffffffffffffffff"}};
        internal MockLink worker;
        public Device[] Discover()
        {
            if(offline)return new Device[0];
            return new[]{instance==null?new Device{id="qa",mumu=true,serial=Serial,state="device",boot=boot}:
                new Device{id=instance.id,serial=instance.serial,state=instance.state,boot=boot,verifiedGenymotion=instance.verifiedGenymotion}};
        }
        public string Shell(string serial,string command)
        {
            if(command=="settings get global http_proxy")return ":0";
            if(command=="dumpsys vpn_management")return "Active vpn type: "+(vpnBusy||active!=""?"1":"-1");
            if(command.StartsWith("dumpsys activity service"))return active==""?"":"PPM_TUN="+active.Substring(0,16);
            if(command.StartsWith("pm list packages"))return installed?
                "package:org.localprobe.ppmcompanion versionCode:"+(oldApp?"1":"2")+"\npackage:org.localprobe.pathcheck versionCode:1":"";
            if(command.StartsWith("cmd package resolve-activity"))return installed?"org.localprobe.ppmcompanion/.TunnelControl":"";
            if(command.StartsWith("pm list instrumentation"))return failCheck?"":"instrumentation:org.localprobe.pathcheck/.PathCheck";
            if(command.StartsWith("am start -n "))
            {
                string key=command.Substring(command.IndexOf("--es key ")+9,64);
                if(command.EndsWith("--ez stop true")){stops++;if(active==key)active="";}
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
            Console.WriteLine("PASS M5 VPN conflict, consent failure, APK install/update, handshake failure, redaction, path checks, ADB restart, worker exit, reboot, external takeover, crash, offline cleanup");
            GenymotionChecks(open,adb);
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
