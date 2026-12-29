using System;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        const string Rotation="session-round-robin";
#if M5
        int ControllerPort { get { return Layout.Sandbox || isolatedCheck ? 29881 : 29781; } }
        bool isolatedCheck;
#else
        const int ControllerPort=29781;
#endif
        string ControllerAddress { get { return "127.0.0.1:"+ControllerPort; } }
        const string HealthUrl="https://www.gstatic.com/generate_204";
        readonly string secret=SecretBox.Token();
        readonly SortedDictionary<int,JObject> ports=new SortedDictionary<int,JObject>();
#if M7
        sealed class ProbeStatus
        {
            internal string state,code,detail,description;

            internal static ProbeStatus Online(JObject exit,string description)
            {
                return new ProbeStatus{state="online",description=description,
                    code=(string)exit["country_code"],detail=exit["latencyMs"]+" ms"};
            }
        }
        readonly Dictionary<int,ProbeStatus> probes=new Dictionary<int,ProbeStatus>();
#else
        readonly Dictionary<int,string> probes=new Dictionary<int,string>();
#endif
        readonly Dictionary<int,Lease> sessions=new Dictionary<int,Lease>();
        WorkerJob core;
        Process process;
        string Config { get { return Local(@"core\config.yaml"); } }
        Database History { get { return databases["proxy-sessions"]; } }
        internal sealed class Lease
        {
            public string sessionId,launchId,profileId,state,nodeId,nodeName;
            public int port;
            public long createdAt;
            public long? startedAt,endedAt;
        }
        static bool Allowed(int port) { return port>=29600 && port<29700; }
        internal static bool Listening(int port)
        {
            using(var socket=new TcpClient(AddressFamily.InterNetwork))
            {
                try
                {
                    var task=socket.ConnectAsync(IPAddress.Loopback,port);
                    return task.Wait(250) && socket.Connected;
                }
                catch { return false; }
            }
        }
        static void CheckFree(int port,bool udp=true)
        {
            try
            {
                using(var tcp=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp))
                using(var datagram=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp))
                {
                    var ep=new IPEndPoint(IPAddress.Loopback,port);
                    tcp.ExclusiveAddressUse=true;
                    tcp.Bind(ep);
                    if (udp) { datagram.ExclusiveAddressUse=true; datagram.Bind(ep); }
                }
            }
            catch(SocketException){ throw new UserError("本机端口 "+port+" 已被占用或不可用，未接管原服务。"); }
        }
        static JObject Request(string url,int timeout,string header,string token,object body=null,string method=null)
        {
            var req=(HttpWebRequest)WebRequest.Create(url);
            req.Proxy=null;
            req.AllowAutoRedirect=false;
            req.KeepAlive=false;
            req.Timeout=req.ReadWriteTimeout=timeout;
            req.Headers[header]=token;
            req.Method=method ?? (body==null ? "GET":"POST");
            if (body!=null)
            {
                var bytes=Encoding.UTF8.GetBytes(Files.Json(body));
                req.ContentType="application/json";
                req.ContentLength=bytes.Length;
                using(var output=req.GetRequestStream()) output.Write(bytes,0,bytes.Length);
            }
            using(var res=(HttpWebResponse)req.GetResponse())
            using(var reader=new StreamReader(res.GetResponseStream()))
            {
                Require((int)res.StatusCode<300,"本机接口返回异常。");
                string response=reader.ReadToEnd();
                return response.Length==0 ? new JObject() : Files.Parse(response);
            }
        }
        bool CoreAlive() { return process!=null && !process.HasExited; }
        JObject Controller(string route,int ms=4000,object body=null,string method=null)
        {
            Require(CoreAlive() && EntryTable.Owns(process.Id,ControllerPort),"内核已退出或控制端口归属异常。");
            return Request("http://"+ControllerAddress+route,ms,"Authorization","Bearer "+secret,body,method);
        }
        void LoadPools()
        {
            ReplayPoolCommit();
            var data=Files.Read(Local("pools.json"));
            if (data.HasValues)
            {
                Require((int)data["version"]==2,"代理池文件版本不支持。");
                foreach(var p in ((JObject)data["ports"]).Properties())
                {
                    int port=Int32.Parse(p.Name);
                    Require(Allowed(port),"端口超出桌面版范围。");
                    ports.Add(port,(JObject)p.Value);
                }
            }
            foreach(var row in History.Query("SELECT record FROM proxy_sessions WHERE state!='ended'"))
            {
                var lease=Files.Parse((string)row["record"]).ToObject<Lease>();
                lease.state="recovery-required";
                sessions.Add(lease.port,lease);
                SaveLease(lease);
            }
        }
        void WritePools() { Files.Save(Local("pools.json"),new {version=2,ports}); }

        // A restore or subscription change spans SQLite and a JSON file. Commit the intended pool
        // state in the same SQLite transaction as the new subscriptions. If
        // interrupted after COMMIT, the next startup finishes the JSON write.
        void StagePoolCommit()
        {
            Subs.Query("CREATE TABLE IF NOT EXISTS desktop_restore(id INTEGER PRIMARY KEY,pools TEXT NOT NULL)");
            Subs.Query("INSERT OR REPLACE INTO desktop_restore VALUES(1,?)",Files.Json(new {version=2,ports}));
        }
        void ReplayPoolCommit()
        {
            if(Subs.One("SELECT 1 FROM sqlite_master WHERE type='table' AND name='desktop_restore'")==null) return;
            var row=Subs.One("SELECT pools FROM desktop_restore WHERE id=1");
            if(row==null) return;
            Files.Save(Local("pools.json"),Files.Parse((string)row["pools"]));
            Subs.Query("DELETE FROM desktop_restore WHERE id=1");
        }
        Pool[] Pools()
        {
            return ports.Select(pair=>{
                int port=pair.Key;
                var item=pair.Value;
                var ids=item["nodeIds"].ToObject<string[]>();
                var node=view.nodes.FirstOrDefault(n=>n.id==ids[0]);
                Lease current;
                sessions.TryGetValue(port,out current);
#if M7
                ProbeStatus check;
                if(!probes.TryGetValue(port,out check))check=new ProbeStatus();
                string probe=check.description;
#else
                string probe;
                probes.TryGetValue(port,out probe);
#endif
                JObject browser;
                bindings.TryGetValue(port,out browser);
                return new Pool {
#if M6
                    alias=(string)item["alias"]??"",optionsJson=Files.Json(item["strategyOptions"]??new JObject()),created=(long?)item["createdAt"]??0,
#endif
#if M7
                    activeId=current==null?null:current.nodeId,probeState=check.state,probeDetail=check.detail,probeCode=check.code,
#endif
                    ids=ids,port=port,name=node==null ? "节点已失效" : node.name,
                    protocol=(string)item["protocol"],strategy=(string)item["strategy"],enabled=(bool?)item["enabled"] ?? true,
                    stale=ids.Any(id=>!available.Contains(id)),probe=probe ?? "",
                    session=current==null?"":current.state,sessionId=current==null?"":current.sessionId,
                    sessionNode=current==null?"":current.nodeName,browser=browser==null?"":(string)browser["window_name"],
                    browserState=running.Contains(port)?"running":""
                };
            }).ToArray();
        }
        JObject Configuration()
        {
            var listeners=new JArray();
            var groups=new JArray();
            var use=new HashSet<string>(available);
            foreach(var p in Pools().Where(p=>p.enabled))
            {
                use.UnionWith(p.ids);
                string name="PPM-"+p.port;
                string type=p.strategy;
                string[] nodes=p.ids.Select(id=>"ppm-node-"+id).ToArray();
                bool balance=type=="consistent-hashing" || type=="round-robin";
                if (type==Rotation)
                {
                    type="select";
                    nodes=new[]{p.session=="active" ? "ppm-node-"+sessions[p.port].nodeId : "REJECT"};
                }
                var group=JObject.FromObject(new {name,type=balance?"load-balance":type,proxies=nodes});
                if(balance) group["strategy"]=p.strategy;
                var options=ports[p.port]["strategyOptions"] as JObject ?? new JObject();
                if (type!="select")
                {
                    group["url"]=(string)options["healthCheckUrl"] ?? HealthUrl;
                    group["interval"]=(int?)options["intervalSeconds"] ?? 60;
                    group["max-failed-times"]=(int?)options["maxFailedTimes"] ?? 3;
                    group["timeout"]=(int?)options["timeoutMs"] ?? 5000;
                    if(type=="url-test") group["tolerance"]=(int?)options["toleranceMs"] ?? 50;
                }
                groups.Add(group);
                listeners.Add(JObject.FromObject(new {name="ppm-"+p.port,type=p.protocol=="SOCKS5"?"socks":p.protocol.ToLowerInvariant(),
                    listen="127.0.0.1",port=p.port,proxy=name,udp=true}));
            }
            var proxies=new JArray();
            foreach(var id in use)
            {
                Require(raw.ContainsKey(id),"代理池存在无法读取的节点。");
                var node=(JObject)raw[id].DeepClone();
                node["name"]="ppm-node-"+id;
                string address;
                if (importedRoutes.TryGetValue(id,out address)) node["server"]=address;
#if M7
                JObject confirmed;
                if(confirmedEntries.TryGetValue(id,out confirmed)) SetEntry(node,confirmed);
#endif
                proxies.Add(node);
            }
            var config=new JObject {
                {"allow-lan",false},{"bind-address","127.0.0.1"},{"mode","rule"},{"log-level","warning"},
                {"ipv6",true},{"external-controller",ControllerAddress},{"secret",secret},
                {"proxies",proxies},{"proxy-groups",groups},{"listeners",listeners},{"rules",new JArray("MATCH,DIRECT")}
            };
            if(dns!=null) config["dns"]=dns;
            return config;
        }
        void CheckListeners()
        {
            foreach (var p in Pools().Where(p=>p.enabled))
            {
                int tries=0;
                while (!CoreAlive() || !EntryTable.Owns(process.Id,p.port) || !Listening(p.port))
                {
                    if (++tries>15) throw new UserError("端口 "+p.port+" 未能启动。");
                    Thread.Sleep(80);
                }
            }
        }
        void StartCore()
        {
            CheckFree(ControllerPort,false);
            foreach(var p in Pools().Where(p=>p.enabled)) CheckFree(p.port);
            Directory.CreateDirectory(Local("core"));
            Files.Save(Config,Configuration());
            core=new WorkerJob(Path.Combine(root,@"runtime\mihomo.exe"),"-d \""+Local("core")+"\"");
            process=Process.GetProcessById(core.ProcessId);
            view.corePid=core.ProcessId;
            for(int i=0;i<90 && CoreAlive();i++)
            {
                if(!EntryTable.Owns(process.Id,ControllerPort)) {Thread.Sleep(100);continue;}
                try { view.version=(string)Controller("/version",800)["version"]; }
                catch (WebException) { Thread.Sleep(100); continue; }
                Require(!String.IsNullOrEmpty(view.version),"内核版本无效。");
                CheckListeners();
                WritePools();
                return;
            }
            throw new UserError("Mihomo 启动失败，请检查代理节点和本机端口。");
        }
        void StopCore()
        {
            if(core!=null) core.Dispose();
            if(process!=null) { process.WaitForExit(4000); process.Dispose(); process=null; }
            if (core!=null) try { File.Delete(Config); } catch(IOException) {}
            core=null;
        }
        void Reload()
        {
#if M6
            CancelMonitoring();
#endif
            Files.Save(Config,Configuration());
            Controller("/configs?force=true",12000,new { path=Config },"PUT");
            CheckListeners();
#if M7
            acceptanceSince=Files.Now;
#endif
        }
        void RestoreCore()
        {
            try { Reload(); }
            catch { StopCore(); throw new UserError("无法恢复原配置，已停止内核。请重新打开应用。"); }
        }

        static void ValidateStrategyOptions(JObject options)
        {
            if(options["healthCheckUrl"]!=null) ValidateHealth((string)options["healthCheckUrl"]);
            foreach(var limit in new[]{new {key="timeoutMs",min=500,max=60000},new {key="intervalSeconds",min=10,max=86400},
                new {key="toleranceMs",min=0,max=5000},new {key="maxFailedTimes",min=1,max=20}})
                if(options[limit.key]!=null) Require((int)options[limit.key]>=limit.min && (int)options[limit.key]<=limit.max,"策略参数超出范围。");
        }

        void EndBoundSessions(IEnumerable<int> affected)
        {
            // Check the entire selection before ending any browser session.
            var active=affected.Where(sessions.ContainsKey).ToArray();
            foreach(int port in active)
            {
                JObject binding;
                Require(bindings.TryGetValue(port,out binding) && sessions[port].profileId==(string)binding["dir_id"],
                    "请先结束端口 "+port+" 的独立代理会话。");
            }
            foreach(int port in active) End(port,sessions[port].sessionId);
        }

        void ReleaseBindings(HashSet<int> affected)
        {
            if(affected.Count==0) return;
#if M7
            foreach(var id in reconnects.Where(pair=>affected.Contains(pair.Value.port)).Select(pair=>pair.Key).ToArray())
                reconnects.Remove(id);
#endif
            var ids=devices.BoundDevices(affected);
            foreach(string id in ids)
            {
                devices.Disconnect(id);
#if M7
                deviceReports.Remove(id);
#endif
            }
            // Disconnect persists the restore request before touching Android.
            // Offline devices keep their original proxy and tunnel details for the next scan.
            if(ids.Length>0) view.devices=devices.Scan(false);
            var bound=affected.Where(bindings.ContainsKey).ToArray();
            if(bound.Length==0) return;
            Roxy.Transaction(()=>{
                foreach(int port in bound) Roxy.Query("DELETE FROM roxy_bindings WHERE port=?",port);
            });
            foreach(int port in bound) bindings.Remove(port);
        }

        void SavePool(JObject input,int port)
        {
            Require(Allowed(port),"请选择 29600–29699 范围内的端口。");
            JObject old;
            ports.TryGetValue(port,out old);
            bool removing=(string)input["action"]=="removePool";
            if (removing)
            {
                Require(old!=null,"找不到代理池。");
                EndBoundSessions(new[]{port});
                ports.Remove(port);
            }
            else
            {
                Require(!bindings.ContainsKey(port) && !devices.Bound(port) && !sessions.ContainsKey(port),"请先解除设备、会话或浏览器绑定。");
                Require((old!=null)==((bool?)input["edit"] ?? false),"代理池状态有变化，请刷新。");
                string type=(string)input["strategy"], protocol=(string)input["protocol"];
                var ids=input["ids"].ToObject<string[]>();
                bool enabled=(bool?)input["enabled"] ?? true;
                Require(new[]{"select","fallback","url-test","consistent-hashing","round-robin",Rotation}.Contains(type)
                    && new[]{"Mixed","HTTP","SOCKS5"}.Contains(protocol),"代理策略或协议无效。");
#if M7
                Require(ids.Length<=64 && ids.Distinct().Count()==ids.Length && ids.Length>=(type=="select"?1:2),"请检查节点数量。");
#else
                Require(ids.Length<=64 && ids.Distinct().Count()==ids.Length && (type=="select"?ids.Length==1:ids.Length>=2),"请检查节点数量。");
#endif
                Require(ids.All(available.Contains) || (!enabled && old!=null && JToken.DeepEquals(old["nodeIds"],input["ids"])),"请使用有效节点。");
                if(enabled && (old==null || !(bool)old["enabled"])) CheckFree(port);
#if M6
                string alias=((string)input["alias"]??(old==null?null:(string)old["alias"])??"").Trim();
                Require(alias.Length<=80 && !alias.Any(Char.IsControl),"代理池别名无效。");
                var options=input["strategyOptions"] as JObject ?? (old==null?null:old["strategyOptions"] as JObject) ?? new JObject();
#else
                var options=input["strategyOptions"] as JObject ?? new JObject();
#endif
                ValidateStrategyOptions(options);
                ports[port]=JObject.FromObject(new {protocol,enabled,strategy=type,nodeIds=ids,nodeId=ids[0],strategyOptions=options});
#if M6
                ports[port]["alias"]=alias;
                ports[port]["createdAt"]=old==null?Files.Now:((long?)old["createdAt"]??Files.Now);
#endif
            }
            try
            {
                Reload();
                if(removing) ReleaseBindings(new HashSet<int>{port});
                WritePools();
            }
            catch
            {
                if (old!=null) ports[port]=old; else ports.Remove(port);
                RestoreCore(); throw;
            }
            view.entry=null;
            probes.Remove(port);
            LoadEntries();
        }

        void SaveLease(Lease s)
        {
            History.Query("UPDATE proxy_sessions SET state=?,record=? WHERE session_id=?",s.state,Files.Json(s),s.sessionId);
        }
        int Measure(string id,string url,int ms)
        {
            try
            {
                return (int)Controller("/proxies/ppm-node-"+Uri.EscapeDataString(id)+"/delay?timeout="+ms+"&url="+Uri.EscapeDataString(url),ms+1500)["delay"];
            }
            catch { return -1; }
        }
        void Begin(int port,string launch,string client)
        {
            var p=Pools().FirstOrDefault(x=>x.port==port);
            Require(p!=null && p.enabled && !p.stale && p.strategy==Rotation && !sessions.ContainsKey(port),"请检查会话池状态。");
            var last=History.One("SELECT node_id FROM proxy_session_cursor WHERE port=?",port);
            int offset=last==null ? 0 : Array.IndexOf(p.ids,(string)last["node_id"])+1;
            var options=ports[port]["strategyOptions"] as JObject ?? new JObject();
            string url=(string)options["healthCheckUrl"] ?? HealthUrl;
            ValidateHealth(url);
            var timer=Stopwatch.StartNew();
            string id=null;
            foreach(var candidate in p.ids.Skip(offset).Concat(p.ids.Take(offset)))
            {
                if (last!=null && (string)last["node_id"]==candidate) continue;
                if (Measure(candidate,url,Math.Max(500,Math.Min(10000,(int?)options["timeoutMs"] ?? 5000)))>=0) { id=candidate; break; }
                if (timer.ElapsedMilliseconds>=30000) break;
            }
            Require(id!=null,"没有通过检测的新节点，端口继续拒绝转发。");
            var lease=new Lease {port=port,profileId=client,launchId=launch,sessionId=Guid.NewGuid().ToString(),
                state="preparing",nodeId=id,nodeName=(string)raw[id]["name"],createdAt=Files.Now};
            History.Query("INSERT INTO proxy_sessions VALUES(?,?,?,?,?)",lease.sessionId,port,launch,lease.state,Files.Json(lease));
            sessions.Add(port,lease);
            try
            {
                lease.state="active"; lease.startedAt=Files.Now;
                Reload();
                History.Transaction(()=>{
                    SaveLease(lease);
                    History.Query("INSERT OR REPLACE INTO proxy_session_cursor VALUES(?,?)",port,id);
                });
            }
            catch { End(port,lease.sessionId); throw; }
        }
        void End(int port,string id)
        {
            Require(sessions.ContainsKey(port) && sessions[port].sessionId==id,"会话已变化，请刷新。");
            var lease=sessions[port];
            lease.state="recovery-required";
            SaveLease(lease);
            if (CoreAlive() && !closed)
            {
                try
                {
                    Reload();
                    var connections=Controller("/connections")["connections"] as JArray;
                    if (connections!=null)
                        foreach(var item in connections.Where(c=>c["chains"]!=null && c["chains"].Values<string>().Contains("PPM-"+port)))
                            Controller("/connections/"+Uri.EscapeDataString((string)item["id"]),3000,null,"DELETE");
                }
                catch { StopCore(); throw new UserError("无法确认会话已经断开，已停止内核。"); }
            }
            lease.state="ended"; lease.endedAt=Files.Now;
            SaveLease(lease);
            sessions.Remove(port);
            running.Remove(port);
            observedWindows.Remove(port);
            probes.Remove(port);
        }
    }
}
