using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed class FakeAdb:IAdb
    {
        internal string proxy="127.0.0.1:17903",state="device";
        internal bool hidden,denied;
        internal int writes;
        internal Dictionary<int,int> tunnels=new Dictionary<int,int>{{27900,17903}};
        public Device[] Discover()
        {
            return hidden?new Device[0]:new[]{new Device{id="qa",serial="test",state=state,name="test"}};
        }
        public string Shell(string serial,string command)
        {
            if(command=="settings get global http_proxy") return proxy;
            writes++;
            if(denied) throw new IOException();
            proxy=command.Contains("delete")?"null":command.Split(' ').Last();
            return "";
        }
        public string Reverse(string serial,string command)
        {
            if(command=="list-forward") return String.Join("\n",tunnels.Select(t=>"host-1 tcp:"+t.Key+" tcp:"+t.Value));
            writes++;
            if(command.StartsWith("killforward:")) tunnels.Remove(Int32.Parse(command.Split(':').Last()));
            else
            {
                string[] endpoints=command.Split(';');
                tunnels.Add(Int32.Parse(endpoints[0].Split(':').Last()),Int32.Parse(endpoints[1].Split(':').Last()));
            }
            return "";
        }
        public void Dispose(){}
    }
    internal static class NativeChecks
    {
        internal static void Assert(bool pass)
        {
            if(!pass) throw new InvalidOperationException("Native check failed.");
        }
        static void Reject(Action action)
        {
            try {action();}
            catch(UserError) {return;}
            throw new InvalidOperationException("Expected rejection.");
        }
        static void Devices(string directory,int port)
        {
            var adb=new FakeAdb();
            string journal=Path.Combine(directory,"devices.json");
            Func<Android> open=()=>new Android(journal,false,adb);
            var devices=open();
            Action attach=()=>devices.Connect("qa",port);
            Assert(devices.Scan(false)[0].state=="external");
            Reject(attach);
            foreach(var status in new[]{"unauthorized","offline","ambiguous"})
            {
                adb.state=status;
                Reject(attach);
            }
            Assert(adb.writes==0);
            adb.state="device";
            adb.proxy="null";
            adb.denied=true;
            Reject(attach);
            Assert(adb.tunnels.Count==1);
            adb.denied=false;
            attach();
            Assert(adb.proxy=="127.0.0.1:27901" && devices.Scan(false)[0].state=="connected");
            adb.hidden=true;
            Assert(devices.Scan(false)[0].state=="offline");
            adb.hidden=false;
            adb.tunnels.Remove(27901);
            devices.Scan(false);
            int before=adb.writes;
            devices.Scan(false);
            Assert(adb.writes==before && adb.tunnels[27901]==port);
            adb.hidden=true;
            devices.Dispose();
            devices=open();
            Assert(devices.Scan(true)[0].state=="pending");
            adb.hidden=false;
            devices.Scan(false);
            Assert(adb.proxy=="null" && adb.tunnels.Count==1);
            attach();
            devices=open();
            devices.Scan(true);
            Assert(adb.proxy=="null" && devices.Count==0);
            attach();
            adb.proxy="127.0.0.1:17903";
            devices.Dispose();
            Assert(adb.proxy=="127.0.0.1:17903");
            adb.proxy=":0";
            attach();
            adb.tunnels[27901]=17904;
            devices.Dispose();
            Assert(devices.Count==1 && adb.tunnels[27901]==17904 && adb.proxy=="127.0.0.1:27901");
            adb.tunnels.Remove(27901);
            devices.Dispose();
            Assert(adb.proxy==":0" && adb.tunnels.Count==1 && adb.tunnels[27900]==17903);
            Console.WriteLine("PASS Android identity, authorization, rollback, offline exit, wake, crash and external ownership");
        }
        static int Main(string[] args)
        {
#if M5
            if(args.Length==2 && args[1]=="gateway") return VpnChecks.GatewayProcess(args[0]);
#endif
            string folder=Path.Combine(Path.GetTempPath(),"ppm-native-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var listener=new TcpListener(IPAddress.Loopback,0);
                listener.Start();
                try { Devices(folder,((IPEndPoint)listener.LocalEndpoint).Port); } finally { listener.Stop(); }
#if M5
                VpnChecks.Run(folder,args[0]);
#endif
                using(var manager=new Session(args[0])) manager.Fixtures(folder);
                return 0;
            }
            catch(Exception e) { Console.Error.WriteLine(e);return 1; }
        }
    }

    internal sealed partial class Session
    {
        internal void Fixtures(string dir)
        {
            StartAsync(dir,true).GetAwaiter().GetResult();
            int version=1;
            fetch=url=>{
                if(version==3) throw new UserError("offline");
                return "proxies: [{name: Test-"+version+", type: trojan, server: qa.freecatnodles.com, port: 20252, sni: example.invalid, password: test-secret}]";
            };
            Execute(JObject.FromObject(new {action="import",source="https://frontsubapi.miaowuppaa.com/api/v1/client/subscribe?token=fixture",name="fixture"}));
            string id=view.subscriptions.Single().id,first=view.nodes.Single().id;
            var refresh=JObject.FromObject(new {action="refreshSubscription",id});
            version=2;
            Execute(refresh);
            NativeChecks.Assert(view.nodes.Single().id==first && view.nodes.Single().name=="Test-2");
            version=3;
            try { Execute(refresh); } catch(UserError){}
            NativeChecks.Assert(view.nodes.Single().name=="Test-2" && view.subscriptions.Single().failed);
            NativeChecks.Assert(!Files.Json(Snapshot()).Contains("test-secret"));
            string original=File.ReadAllText(Config);
            Execute(JObject.FromObject(new {action="saveEntry",id,enabled=true,speed="fast",extra=new[]{first}}));
            NativeChecks.Assert(view.entry.script.Contains("PPM entry observation") && !view.entry.script.Contains("freecatnodles") &&
                !view.entry.script.Contains("test-secret") && view.entry.script.Contains("Test-2"));
            var events=new List<Sample>{new Sample{at=3000},new Sample{at=18000},new Sample{at=33000}};
            NativeChecks.Assert(Phase(events,15000)==3000);
            events.AddRange(new[]{new Sample{at=9000},new Sample{at=24000},new Sample{at=39000}});
            NativeChecks.Assert(Phase(events,15000)==0);
            Execute(JObject.FromObject(new {action="saveEntry",id,enabled=false,speed="balanced",extra=new[]{first}}));
            NativeChecks.Assert(sampler==null && original==File.ReadAllText(Config));
            Console.WriteLine("PASS remote refresh rollback, redaction, entry plan, phase ambiguity and no live edits");
            Execute(JObject.FromObject(new {action="savePool",port=29600,ids=new[]{first},strategy="select",protocol="Mixed",enabled=false}));
            string template="proxies: [{name: Test-2, type: trojan, server: rotated.example.invalid, port: 20252, sni: example.invalid, password: test-secret}]";
            fetch=url=>template;
            Execute(refresh);
            string rotated=view.nodes.Single().id;
            NativeChecks.Assert(rotated!=first && !Pools().Single().stale && Pools().Single().ids.Single()==rotated);
            NativeChecks.Assert((string)Files.Read(Local("pools.json"))["ports"]["29600"]["nodeId"]==rotated);
            fetch=url=>template.Replace("rotated.","other.").Replace("test-secret","other-secret");
            Execute(refresh);
            NativeChecks.Assert(Pools().Single().stale && Pools().Single().ids.Single()==rotated);
            NativeChecks.Assert(Subs.One("SELECT 1 FROM desktop_restore")==null);
            Console.WriteLine("PASS server-only rotation follows the unique node, changed credentials stay stale");
        }
    }
}
