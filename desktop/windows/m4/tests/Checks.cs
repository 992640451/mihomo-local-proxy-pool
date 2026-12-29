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
#if M7
        static bool CheckCaptureListener(int pid,int port)
        {
            int client=System.Diagnostics.Process.GetCurrentProcess().Id;
            var empty=new int[0];
            var candidate=new ClientSelection{core=pid,client=client,listener=port};
            NativeChecks.Assert(EntryTable.Read(client,pid,empty,port)=="occupied");
            NativeChecks.Assert(EntryTable.Read(pid,client,empty,port)=="unmatched");
            using(var socket=new TcpClient("127.0.0.1",port))
            {
                NativeChecks.Assert(EntryTable.Read(pid,client,empty)=="connected");
                NativeChecks.Assert(CheckedClientSockets(candidate,empty)=="");
                NativeChecks.Assert(EntryTable.Read(pid,-1,empty,port)=="unmatched");
            }
            return true;
        }

        static void EntryCaptureChecks()
        {
            Action<bool> check=NativeChecks.Assert;
            var empty=new HashSet<string>();
            var a=new HashSet<string>{"192.0.2.1"};
            var b=new HashSet<string>{"192.0.2.2"};
            var both=new HashSet<string>{"192.0.2.1","192.0.2.2"};
            var before=new Dictionary<string,string>{{"1:20252:192.0.2.2","192.0.2.2"}};
            var connected=new Dictionary<string,string>(before) {
                {"2:20252:192.0.2.1","192.0.2.1"},{"3:20252:192.0.2.1","192.0.2.1"}};
            check(RequestAddresses(before,connected,connected,before).SetEquals(a));
            check(RequestAddresses(connected,connected,connected,before).Count==0);
            var mixed=new Dictionary<string,string>(connected){{"4:20252:192.0.2.2","192.0.2.2"}};
            var background=new Dictionary<string,string>(before) {
                {"3:20252:192.0.2.1","192.0.2.1"},{"4:20252:192.0.2.2","192.0.2.2"}};
            check(RequestAddresses(before,mixed,mixed,background).SetEquals(a));
            check(RequestAddresses(before,mixed,connected,before).SetEquals(a));
            check(RequestAddresses(before,mixed,mixed,before).SetEquals(both));
            check(RequestAddresses(before,mixed,mixed,mixed).Count==0);
            check(!CaptureComplete(3,new[]{a}) && !CaptureComplete(4,new[]{a,both}));
            check(!CaptureComplete(5,new[]{a}) && !CaptureComplete(9,new[]{a}));
            check(CaptureComplete(9,new[]{both,empty}) && CaptureComplete(10,new[]{a,b}));
            check(CaptureComplete(3,new[]{empty,empty,empty}));
            check(CaptureTimeout(1)==2500 && CaptureTimeout(9)==6500 && CaptureTimeout(10)==6500);
            check(Enumerable.Range(1,MaxCaptureAttempts).Sum(attempt=>CaptureTimeout(attempt))<=33000);
            check(CaptureComplete(2,new[]{a,a}) && CaptureComplete(4,new[]{a,both,a}));
            check(UniqueEntry(new[]{a,both,b,b},20252)=="192.0.2.2");
            check(UniqueEntry(new[]{both,both,a,b,a},20252)=="192.0.2.1");
            check(UniqueEntry(new[]{empty,a,a},20252)=="192.0.2.1");
            Func<string,bool> is204=line=>HttpStatus(new MemoryStream(System.Text.Encoding.ASCII.GetBytes(line+"\r\n\r\n")),"204");
            check(is204("HTTP/1.1 204 No Content") && !is204("HTTP/1.1 502 expected 204 response"));
            Action<HashSet<string>[],string> rejectCapture=(rounds,reason)=>{
                try {UniqueEntry(rounds,20252);check(false);}
                catch(UserError e){check(e.Message.Contains(reason));}
            };
            rejectCapture(new[]{a},"两次 HTTPS");
            rejectCapture(new[]{empty,empty},"节点端口 20252");
            rejectCapture(new[]{a,empty,empty},"仅有 1 次");
            rejectCapture(new[]{a,b},"地址不同");
            rejectCapture(new[]{a,both},"多个入口");
            rejectCapture(new[]{a,both,b},"多个入口");
            rejectCapture(new[]{both,both},"多个入口");
            rejectCapture(new[]{a,b,a,b},"地址不同");
            Console.WriteLine("PASS entry capture: socket delta, per-round deduplication, missing, rotating and ambiguous addresses");
        }

        static void ExitVerificationChecks()
        {
            int attempts=0;
            var japan=new JObject{{"country_code","JP"}};
            var result=CheckedExitResponse(()=>{
                if(++attempts==1)throw new IOException();
                return japan;
            },"HTTP","JP");
            NativeChecks.Assert(result==japan && attempts==2);
            attempts=0;
            result=CheckedExitResponse(()=>{
                if(++attempts==1)throw new System.Net.Sockets.SocketException();
                return japan;
            },"HTTP","ZZ");
            NativeChecks.Assert(result==japan && attempts==2);
            Action<Func<JObject>,int> reject=(query,limit)=>{
                attempts=0;
                try {CheckedExitResponse(()=>{attempts++;return query();},"SOCKS5","JP");NativeChecks.Assert(false);}
                catch(UserError e){NativeChecks.Assert(attempts==limit && e.Message.Contains("SOCKS5"));}
            };
            reject(()=>{throw new IOException();},2);
            reject(()=>{throw new UserError("端口已变化");},1);
            reject(()=>{throw new System.Security.Authentication.AuthenticationException();},1);
            reject(()=>new JObject{{"country_code","US"}},1);
            reject(()=>new JObject(),1);
            attempts=0;
            RequireHealthyEntry(()=>++attempts==2?100:-1);
            NativeChecks.Assert(attempts==2);
            attempts=0;
            try {RequireHealthyEntry(()=>{attempts++;return -1;});NativeChecks.Assert(false);}
            catch(UserError){NativeChecks.Assert(attempts==3);}
            var calls=new List<bool>();
            Func<bool,JObject> exit=socks=>{
                calls.Add(socks);
                return new JObject{{"country_code",socks?"BR":"JP"},{"latencyMs",socks?618:422}};
            };
            var mixed=RetestEntryPort("Mixed","fixture",exit);
            NativeChecks.Assert(calls.SequenceEqual(new[]{false,true}) && mixed.state=="online" &&
                mixed.code=="JP" && mixed.detail=="422 ms" && mixed.description.Contains("SOCKS5 618 ms"));
            calls.Clear();
            var http=RetestEntryPort("HTTP","fixture",exit);
            NativeChecks.Assert(calls.SequenceEqual(new[]{false}) && http.detail==mixed.detail && http.code==mixed.code);
            calls.Clear();
            var socksOnly=RetestEntryPort("SOCKS5","fixture",exit);
            NativeChecks.Assert(calls.SequenceEqual(new[]{true}) && socksOnly.code=="BR" && socksOnly.detail=="618 ms");
            try
            {
                RetestEntryPort("Mixed","fixture",socks=>{if(socks)throw new UserError("SOCKS5");return exit(false);});
                NativeChecks.Assert(false);
            }
            catch(UserError error){NativeChecks.Assert(error.Message=="SOCKS5");}
            Console.WriteLine("PASS entry port retest: measured country, latency, Mixed tooltip and secondary failure");
            Console.WriteLine("PASS entry exit verification: bounded transport retry, listener, certificate and region failures");
        }

        static CertificateIdentity TestCertificate(System.Security.Cryptography.RSA key,string name)
        {
            var request=new System.Security.Cryptography.X509Certificates.CertificateRequest(
                "CN="+name,key,System.Security.Cryptography.HashAlgorithmName.SHA256,
                System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            using(var cert=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1),DateTimeOffset.UtcNow.AddHours(1)))
                return new CertificateIdentity(cert.RawData);
        }

        void PinHistoryChecks(EntryDraft draft)
        {
            Action<bool> check=NativeChecks.Assert;
            CertificateIdentity first,reissued,unknown;
            using(var key=new System.Security.Cryptography.RSACng(2048))
            {
                first=TestCertificate(key,"first.invalid");
                reissued=TestCertificate(key,"second.invalid");
            }
            using(var key=new System.Security.Cryptography.RSACng(2048))
                unknown=TestCertificate(key,"other.invalid");
            check(first.pin!=reissued.pin && first.spki==reissued.spki && first.spki!=unknown.spki);
            var legacy=draft.Route();
            legacy["pin"]=first.pin;
            var history=PinHistory.Read(legacy);
            check(history.Match(first.pin,first.spki)==PinTrust.Certificate);
            check(history.Match(reissued.pin,reissued.spki)==PinTrust.Unknown);
            check(history.Observe(first.pin,unknown.pin,unknown.spki));
            check(!history.Observe(first.pin,unknown.pin,unknown.spki));
            check(history.Match(unknown.pin,unknown.spki)==PinTrust.Unknown);
            check(history.Observe(first.pin,first.pin,first.spki));
            check(!history.Observe(first.pin,first.pin,first.spki));
            check(history.Observe(first.pin,unknown.pin,unknown.spki));
            check(history.Observe(first.pin,first.pin,first.spki));
            check(history.events.Last().result=="恢复原证书");
            check(history.Match(reissued.pin,reissued.spki)==PinTrust.PublicKey);
            var change=new PinChange{previous=first.pin,pin=reissued.pin,spki=reissued.spki};
            AuthorizeRenewal(history,change,null,reissued);
            Action<string,CertificateIdentity> refuse=(approval,live)=>{
                try {AuthorizeRenewal(history,change,approval,live);check(false);}catch(UserError){}
            };
            refuse(null,first);
            refuse(reissued.pin,unknown);
            history.Commit(reissued.pin,reissued.spki,Files.Now);
            change.previous=reissued.pin;
            change.pin=first.pin;
            change.spki=first.spki;
            AuthorizeRenewal(history,change,null,first);
            change.pin=unknown.pin;
            change.spki=unknown.spki;
            change.trust=PinTrust.Certificate;
            refuse(null,unknown);
            refuse(first.pin,unknown);
            AuthorizeRenewal(history,change,unknown.pin,unknown);
            change.trust=PinTrust.Unknown;
            check(!change.Automatic);
            change.smartRegion="BR";
            refuse(null,unknown); // A stale or forged UI selection cannot opt in.
            history.smartRegion="BR";
            check(change.Automatic);
            AuthorizeRenewal(history,change,null,unknown);
            refuse(null,reissued);
            var candidate=new EntryDraft{pin=unknown.pin,spki=unknown.spki,smartRegion="BR"};
            int samples=0;
            RequireStableCertificate(candidate,()=>{samples++;return unknown;});
            check(samples==3);
            for(int fail=1;fail<=3;fail++)
            {
                samples=0;
                try {RequireStableCertificate(candidate,()=>++samples==fail?first:unknown);check(false);}
                catch(UserError){check(samples==fail);}
            }
            candidate.spki=first.spki;
            try {RequireStableCertificate(candidate,()=>unknown);check(false);}catch(UserError){}
            history.smartRegion=null;
            refuse(null,unknown);
            Console.WriteLine("PASS smart mode: opt-in, three matching certificates and keys, interrupted rotation, revocation");
            for(int i=0;i<110;i++)history.Record(unknown.pin,unknown.spki,"event "+i,Files.Now);
            legacy["pinHistory"]=JObject.FromObject(history);
            history=PinHistory.Read(Files.Parse(Files.Json(legacy)));
            check(history.events.Count==100 && history.events.Last().Label.Contains("event 109"));
            check(history.Match(unknown.pin,unknown.spki)==PinTrust.Unknown);
            check(history.Match(first.pin,first.spki)==PinTrust.Certificate);
            check(history.Match(reissued.pin,reissued.spki)==PinTrust.Certificate);
            foreach(string field in new[]{"ip","network","scope"})
            {
                var changed=(JObject)legacy.DeepClone();
                changed[field]="changed";
                check(!SameEntry(changed,draft));
            }
            Console.WriteLine("PASS certificate history: legacy bootstrap, same SPKI, returning pin, unknown key, stale approval, scoped history");
        }

        void PinRenewalChecks(string provider,string id,EntryDraft draft)
        {
            Action<bool> check=NativeChecks.Assert;
            var pool=new Pool{port=29600,ids=new[]{id},protocol="Mixed",enabled=true,strategy="select"};
            var pools=new[]{pool};
            var original=raw[id];
            var node=raw[id]=(JObject)original.DeepClone();
            try
            {
                check(PinTarget(pool,id,pools)==null);
                node["skip-cert-verify"]=true;
                check(PinTarget(pool,id,pools)==null);
                var saved=confirmedEntries[id]=draft.Route();
                saved["scope"]=EntryScope(accounts[provider],id);
                var target=PinTarget(pool,id,pools);
                check(target!=null && target.affected.SequenceEqual(new[]{29600}) && target.endpoint["password"]==null);
                target.expires=Files.Now+600000;
                check(target.Matches(PinTarget(pool,id,pools),Files.Now));
                check(!target.Matches(PinTarget(pool,id,pools),target.expires));
                var sibling=(JObject)saved.DeepClone();
                check(!target.Automatic && !ConcreteRegion("ZZ") && !ConcreteRegion("EU"));
                ChangeSmartMode(saved,target,true);
                var enabled=PinTarget(pool,id,pools);
                check(enabled.Automatic && enabled.smartRegion=="BR" && !target.Matches(enabled,Files.Now));
                check(PinHistory.Read(sibling).smartRegion==null);
                check(PinHistory.Read(Files.Parse(Files.Json(saved))).smartRegion=="BR");
                ChangeSmartMode(saved,enabled,false);
                check(!enabled.Matches(PinTarget(pool,id,pools),Files.Now));
                check(!PinTarget(pool,id,pools).Automatic && PinHistory.Read(saved).trusted.ContainsKey(target.previous));
                foreach(string field in new[]{"ip","pin","network","scope"})
                {
                    var previous=(string)saved[field];
                    saved[field]=field=="ip"?"192.0.2.3":"changed";
                    check(!target.Matches(PinTarget(pool,id,pools),Files.Now));
                    saved[field]=previous;
                }
                node["sni"]="changed.invalid";
                check(PinTarget(pool,id,pools)==null);
                pool.enabled=false;
                check(PinTarget(pool,id,pools)==null);
            }
            finally {raw[id]=original;confirmedEntries.Remove(id);}
            Console.WriteLine("PASS pinned entry renewal: saved address, scope, network, previous pin and expiry");
        }

        void EntryCleanupChecks(JObject sample)
        {
            Action<bool> check=NativeChecks.Assert;
            FileStream held=null;
            string scratch=null;
            var existing=Directory.GetDirectories(profile,"entry-*");
            Func<int,int,bool> holdCache=(pid,port)=>{
                scratch=Directory.GetDirectories(profile,"entry-*").Except(existing).Single();
                held=File.Open(Path.Combine(scratch,"cache.db"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
                return true;
            };
            try
            {
                check(WithEntryCore(sample,holdCache));
                check(!File.Exists(Path.Combine(scratch,"config.yaml")) && File.Exists(Path.Combine(scratch,"cache.db")));
            }
            finally {if(held!=null)held.Dispose();}
            CleanPreviousEntryDirectories();
            check(!Directory.Exists(scratch));
            try
            {
                WithEntryCore<bool>(sample,(pid,port)=>{
                    holdCache(pid,port);
                    throw new UserError("模拟出口验证失败");
                });
                check(false);
            }
            catch(UserError error){check(error.Message=="模拟出口验证失败");}
            finally {if(held!=null)held.Dispose();}
            CleanPreviousEntryDirectories();
            check(!Directory.Exists(scratch));
            string config=Path.Combine(scratch,"config.yaml");
            Directory.CreateDirectory(scratch);
            Files.Save(config,new {name="unrelated"});
            CleanPreviousEntryDirectories();
            check(File.Exists(config));
            using(var locked=File.Open(config,FileMode.Open,FileAccess.Read,FileShare.Read))
                check(!ReleaseEntryDirectory(scratch));
            File.Delete(config);
            Directory.Delete(scratch);
            Console.WriteLine("PASS entry cleanup: cache lock, deferred startup cleanup, original error, unrelated data and locked credentials");
        }

        void EntryRepairChecks(string provider,string id)
        {
            EntryCaptureChecks();
            ExitVerificationChecks();
            Action<bool> check=NativeChecks.Assert;
            check(!ValidEntryIp("127.0.0.1") && !ValidEntryIp("192.168.0.2"));
            var url="https://frontsubapi.miaowuppaa.com/api/v1/client/subscribe?token=fixture";
            var row=JObject.FromObject(new {url,current_group_name="Group",selected_map="{\"Group\":\"Test-2\"}"});
            check(SelectedNode(row,accounts[provider],"rule")=="Test-2");
            try {SelectedNode(row,"unknown","rule");check(false);}catch(UserError){}
            row["selected_map"]="{\"Group\":\"GG\",\"GLOBAL\":\"GC\"}";
            check(SelectedNode(row,accounts[provider],"global")=="GC");
            row["current_group_name"]="GLOBAL";
            check(SelectedNode(row,accounts[provider],"rule")=="GG");
            try {SelectedNode(row,accounts[provider],"direct");check(false);}catch(UserError){}
            row["selected_map"]="{\"Group\":\"GG\",\"Other\":\"GC\",\"GLOBAL\":\"Group\"}";
            check(SelectedNode(row,accounts[provider],"global")=="GG");
            try {SelectedNode(row,accounts[provider],"rule");check(false);}catch(UserError){}
            row["selected_map"]="{\"Group\":\"GLOBAL\",\"GLOBAL\":\"Group\"}";
            try {SelectedNode(row,accounts[provider],"global");check(false);}catch(UserError){}
            Console.WriteLine("PASS entry selection: mode, stale tab, nested groups, direct, ambiguous and cyclic selections");
            var sample=(JObject)raw[id].DeepClone();
            check(!CanConfirmPin(sample,true));
            sample["skip-cert-verify"]=true;
            check(!CanConfirmPin(sample,false) && CanConfirmPin(sample,true));
            var pin=new string('a',64);
            var adapter=System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .First(n=>n.OperationalStatus==System.Net.NetworkInformation.OperationalStatus.Up);
            var draft=new EntryDraft{id=id,ip="192.0.2.1",scope=EntryScope(accounts[provider],id),
                pin=pin,network=EntryNetwork(adapter),country="BR"};
            PinRenewalChecks(provider,id,draft);
            PinHistoryChecks(draft);
            draftEntry=draft;
            draft.revision="initial";
            check(RequireDraft(draft.ticket,id,draft.scope,"initial")==draft);
            Action<string,string,string> reject=(ticket,scope,revision)=>{
                try {RequireDraft(ticket,id,scope,revision);check(false);}catch(UserError){}
            };
            reject("stale",draft.scope,"initial");
            reject(draft.ticket,"changed","initial");
            reject(draft.ticket,draft.scope,"changed");
            draft.expires=Files.Now-1;
            reject(draft.ticket,draft.scope,"initial");
            draftEntry=null;
            check(EntryHealth(JObject.FromObject(new {alive=false,history=new[]{new {delay=0}}}))=="上次检测失败");
            check(EntryHealth(null)=="未检测");
            SetEntry(sample,draft.Route());
            check(!(bool)sample["skip-cert-verify"] && (string)sample["fingerprint"]==pin);
            sample["name"]="ppm-check";
            var folders=Directory.GetDirectories(profile,"entry-*");
            int closedPort=0;
            check(WithEntryCore(sample,(pid,port)=>{
                closedPort=port;
                return EntryTable.Owns(pid,port) && CheckCaptureListener(pid,port);
            }));
            check(EntryTable.Read(-1,-2,new int[0],closedPort)=="waiting");
            EntryCleanupChecks(sample);
            check(Directory.GetDirectories(profile,"entry-*").Length==folders.Length);
            Console.WriteLine("PASS capture readiness: occupied, unpaired, linked, disconnected, and isolated core cleanup");
            string before=CurrentAddress(id);
            int restored=0;
            Action rollback=()=>{restored++;Reload();};
            try {CommitEntry(draft,Reload,()=>{throw new UserError("模拟端口失败");},rollback);check(false);}
            catch(UserError e){check(e.Message.Contains("已回滚"));}
            check(CurrentAddress(id)==before && restored==1 && !File.Exists(OverrideFile));
            draft.spki=new string('b',64);
            CommitEntry(draft,Reload,()=>check(File.ReadAllText(Config).Contains(pin)),rollback);
            string encrypted=File.ReadAllText(OverrideFile);
            check(!encrypted.Contains(pin) && !encrypted.Contains(draft.spki) && !encrypted.Contains(draft.ip));
            LoadNodes();
            check(CurrentAddress(id)==draft.ip && (string)raw[id]["server"]==before);
            check(DraftTrust(draft)==PinTrust.Certificate);
            draft.pin=new string('c',64);
            check(DraftTrust(draft)==PinTrust.PublicKey);
            draft.spki=new string('d',64);
            check(DraftTrust(draft)==PinTrust.Unknown);
            try {CommitEntry(draft,Reload,()=>{throw new UserError("模拟复测失败");},Reload);check(false);}
            catch(UserError e){check(e.Message.Contains("已回滚"));}
            LoadNodes();
            check(DraftTrust(draft)==PinTrust.Unknown && File.ReadAllText(OverrideFile)==encrypted);
            var enabledRoute=(JObject)confirmedEntries[id].DeepClone();
            ChangeSmartMode(enabledRoute,new PinChange{previous=pin},true);
            SaveRoute(id,enabledRoute);
            draft.smartRegion="BR";
            CommitEntry(draft,Reload,()=>check(File.ReadAllText(Config).Contains(draft.pin)),Reload);
            LoadNodes();
            var smartHistory=PinHistory.Read(confirmedEntries[id]);
            check(smartHistory.smartRegion=="BR" && smartHistory.events.Last().result.Contains("智能自动"));
            check(smartHistory.Match(draft.pin,draft.spki)==PinTrust.Certificate);
            encrypted=File.ReadAllText(OverrideFile);
            check(!encrypted.Contains("smartRegion") && !encrypted.Contains(draft.spki));
            Console.WriteLine("PASS smart mode: independent route, encrypted setting and history survive successful commit and restart");
            draft.ip="192.0.2.2";
            try {CommitEntry(draft,()=>{throw new IOException();},()=>check(false),rollback);check(false);}
            catch(UserError e){check(e.Message.Contains("已回滚"));}
            check(restored==2 && CurrentAddress(id)=="192.0.2.1" && File.ReadAllText(OverrideFile)==encrypted);
            var changed=EntryScope(accounts[provider],id);
            check(changed!=EntryScope("different",id));
            File.Delete(OverrideFile);
            LoadNodes();
            Reload();
            check(CurrentAddress(id)==before);
            Console.WriteLine("PASS entry attribution, ambiguity, trust, encrypted overrides, reload, and rollback");
        }
#endif
        FakeAdb AttachTestDevice(int port,bool offline)
        {
            devices.Dispose();
            var adb=new FakeAdb{proxy="127.0.0.1:27901",hidden=offline};
            adb.tunnels.Add(27901,port);
            string file=Local("devices.json");
            Files.Save(file,new {version=1,bindings=new {qa=new {deviceId="qa",port,devicePort=27901,
                previousProxy="null",phase="connected",enabled=true}}});
            devices=new Android(file,false,adb);
            return adb;
        }

        void AttachTestBrowser(int port)
        {
            string window="window-"+port;
            Roxy.Query("INSERT INTO roxy_bindings VALUES(?,?,NULL,?,?,NULL,?,?,?)",port,"fixture",window,window,false,Files.Now,Files.Now);
            LoadBrowser();
            var lease=new Lease{port=port,profileId=window,state="active",sessionId=Guid.NewGuid().ToString(),
                launchId=Guid.NewGuid().ToString(),nodeId=(string)ports[port]["nodeId"]};
            History.Query("INSERT INTO proxy_sessions VALUES(?,?,?,?,?)",lease.sessionId,port,lease.launchId,lease.state,Files.Json(lease));
            sessions.Add(port,lease);
            running.Add(port);
        }

        void SubscriptionRemovalChecks(string id,string retired)
        {
            Action<bool> check=NativeChecks.Assert;
            string current=view.nodes.Single().id;
            Execute(JObject.FromObject(new {action="import",name="keep",source=
                "proxies: [{name: Test-2, type: http, server: keep.example.invalid, port: 8080}, "+
                "{name: Backup, type: http, server: keep.example.invalid, port: 8081}]"}));
            var keep=view.nodes.Where(n=>n.providerId!=id).Select(n=>n.id).ToArray();
            var remove=JObject.FromObject(new {action="removeSubscription",id});
            Action<int,string,string[]> add=(port,strategy,ids)=>Execute(JObject.FromObject(new {
                action="savePool",port,ids,strategy,protocol="HTTP",enabled=false,alias="preserve"
            }));
            add(29601,"fallback",new[]{current,keep[0]});
            add(29602,"round-robin",new[]{keep[1],current,keep[0]});
            add(29603,"select",new[]{keep[0]});
            add(29604,Rotation,new[]{current,keep[1]});
            add(29605,Rotation,keep);
            AttachTestBrowser(29604);
            AttachTestBrowser(29605);
            var adb=AttachTestDevice(29601,false);
#if M7
            reconnects["queued"]=Pools().Single(p=>p.port==29602);
#endif
            string saved=File.ReadAllText(Local("pools.json"));
            string before=Files.Json(ports);
            sessions.Add(29602,new Lease{port=29602,nodeId=keep[1],state="recovery-required"});
            try { Execute(remove); check(false); }
            catch(UserError e) { check(e.Message.Contains("29602")); }
            finally { sessions.Remove(29602); }
            check(Files.Json(ports)==before && File.ReadAllText(Local("pools.json"))==saved && raw.ContainsKey(current));
            check(adb.writes==0 && sessions.Count==2 && bindings.Count==2);
            check(Subs.One("SELECT 1 FROM desktop_restore")==null);
            Execute(remove);
            check(adb.proxy=="null" && !adb.tunnels.ContainsKey(27901) && devices.Count==0);
            LoadBrowser();
            check(bindings.Keys.Single()==29605 && sessions.Keys.Single()==29605 && running.Single()==29605);
#if M7
            check(reconnects.Count==0);
#endif
            check(!ports.ContainsKey(29600) && !raw.ContainsKey(retired) && !raw.ContainsKey(current));
            check(SubscriptionNodeIds(id).Count==0 && view.nodes.Select(n=>n.id).SequenceEqual(keep));
            check((string)ports[29601]["nodeId"]==keep[0] && (string)ports[29601]["strategy"]=="select");
            check((string)ports[29602]["strategy"]=="round-robin" && ports[29602]["nodeIds"].Values<string>().SequenceEqual(keep.Reverse()));
            check(JToken.DeepEquals(ports[29603],Files.Parse(before)["29603"]));
            check((string)ports[29604]["strategy"]=="select" && !(bool)ports[29604]["enabled"]);
            check(JToken.DeepEquals(Files.Read(Local("pools.json"))["ports"],JObject.FromObject(ports)));
            check(!File.ReadAllText(Config).Contains(current) && Subs.One("SELECT 1 FROM desktop_restore")==null);
            Execute(JObject.FromObject(new {action="removePool",port=29605}));
            LoadBrowser();
            check(bindings.Count==0 && sessions.Count==0 && running.Count==0);
            check(History.One("SELECT 1 FROM proxy_sessions WHERE state!='ended'")==null);
            adb=AttachTestDevice(29603,true);
            Execute(JObject.FromObject(new {action="removePool",port=29603}));
            check(!ports.ContainsKey(29603) && devices.Count==1 && view.devices.Single().state=="pending");
            adb.hidden=false;
            devices.Scan(false);
            check(devices.Count==0 && adb.proxy=="null" && !adb.tunnels.ContainsKey(27901));
            Console.WriteLine("PASS automatic device restoration, queued cleanup and browser session release on subscription and port removal");
            Execute(JObject.FromObject(new {action="removeSubscription",id=view.subscriptions.Single().id}));
            check(ports.Count==0 && raw.Count==0 && !Files.Read(Local("pools.json"))["ports"].HasValues);
            Console.WriteLine("PASS subscription removal: retired nodes, mixed pools, session protection, rollback and persistence");
        }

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
#if M7
            EntryRepairChecks(id,first);
#endif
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
            SubscriptionRemovalChecks(id,rotated);
        }
    }
}
