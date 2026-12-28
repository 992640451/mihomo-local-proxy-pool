using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        readonly Dictionary<string,string> accounts=new Dictionary<string,string>();
        readonly Dictionary<string,string> importedRoutes=new Dictionary<string,string>();

        // Reuse only verified routes from the user's local Docker copy. A
        // sampled candidate never changes a live route or subscription data.
        void LoadImportedRoutes()
        {
            importedRoutes.Clear();
            string file=Local("entry-routes.json");
            if(!File.Exists(file)) return;
            var saved=Files.Parse(box.Open((string)Files.Read(file)["protected"]));
            var mappings=saved["accounts"] as JObject;
            if ((int?)saved["version"]!=1 || mappings==null) return;
            foreach (var sub in Subs.Query("SELECT id,url_encrypted FROM subscriptions WHERE enabled=1 AND source_type='url'"))
            {
                var key=AccountKey(box.Open((string)sub["url_encrypted"]));
                var account=key==null ? null : mappings[key] as JObject;
                if (account==null) continue;
                foreach (var n in view.nodes.Where(n=>n.providerId==(string)sub["id"] && n.type=="trojan"))
                {
                    var node=raw[n.id];
                    string host=Normal(node,"server");
                    if (!Regex.IsMatch(host,@"^[a-z0-9-]+\.freecatnodles\.com$") ||
                        String.IsNullOrWhiteSpace((string)node["sni"])) continue;
                    var entry=account[n.id] as JObject;
                    IPAddress ip;
                    if (entry==null || (string)entry["host"]!=host || (int)entry["port"]!=(int)node["port"] ||
                        (string)entry["sni"]!=(string)node["sni"] || entry.Value<long?>("verifiedAt").GetValueOrDefault()<=0 ||
                        !IPAddress.TryParse((string)entry["address"],out ip) ||
                        ip.AddressFamily!=AddressFamily.InterNetwork || !PublicAddress(ip)) continue;
                    importedRoutes[n.id]=ip.ToString();
                }
            }
        }
        readonly Dictionary<string,Entry> plans=new Dictionary<string,Entry>();
        readonly Dictionary<string,int> cycles=new Dictionary<string,int>();
        readonly Dictionary<int,List<Sample>> observations=new Dictionary<int,List<Sample>>();
        readonly HashSet<string> sockets=new HashSet<string>();
        readonly Dictionary<string,HashSet<string>> candidates=new Dictionary<string,HashSet<string>>();
        readonly Dictionary<string,long> checkedAt=new Dictionary<string,long>();
        readonly HashSet<string> verified=new HashSet<string>();
        long lastSample;
        JObject entryData;
        Timer sampler;
        string selected,identity;
        long nextPoll;
        int owner,client;
        internal sealed class Sample { public long at; public string ip; }
        static string AccountKey(string url,bool clientProfile=false)
        {
            Uri uri;
            if(!Uri.TryCreate(url,UriKind.Absolute,out uri) || uri.Scheme!="https" || !uri.IsDefaultPort || uri.UserInfo!="" ||
                uri.AbsolutePath!="/api/v1/client/subscribe") return null;
            const string host="frontsubapi.miaowuppaa.com";
            IPAddress ip;
            if(uri.Host!=host && !(clientProfile && IPAddress.TryParse(uri.Host,out ip) && PublicAddress(ip))) return null;
            var tokens=uri.Query.TrimStart('?').Split('&').Where(x=>x.StartsWith("token=")).ToArray();
            if(tokens.Length!=1 || tokens[0].Length<=6) return null;
            return SecretBox.Hex("https://"+host+"/"+Uri.UnescapeDataString(tokens[0].Substring(6).Replace('+',' ')));
        }
        static string Comparable(string text)
        {
            return Regex.Replace(text,@"[\uD83C][\uDDE6-\uDDFF]|[\s\uFE0F]","").Replace('－','-').Replace('–','-').Replace('—','-').Replace('｜','|');
        }
        Entry Plan(Source source)
        {
            var prefs=entryData["settings"][accounts[source.id]] as JObject ?? new JObject();
            var e=new Entry {id=source.id,enabled=source.enabled,extra=prefs["extra"]==null?new string[0]:prefs["extra"].Values<string>().ToArray(),
                speed=(string)prefs["speed"] ?? "balanced",state="disabled"};
            var bound=new HashSet<string>(Pools().Where(p=>p.enabled).SelectMany(p=>p.ids));
            e.nodes=view.nodes.Where(n=>n.providerId==source.id && n.type=="trojan" && (string)raw[n.id]["sni"]!=null &&
                ((string)raw[n.id]["network"] ?? "tcp")=="tcp" && (int)raw[n.id]["port"]>=1024 &&
                Regex.IsMatch((string)raw[n.id]["server"],@"^[a-z0-9-]+\.freecatnodles\.com$",RegexOptions.IgnoreCase))
                .OrderBy(n=>n.id,StringComparer.Ordinal).Select(n=>new Target{id=n.id,name=n.name,bound=bound.Contains(n.id),observations=""}).ToArray();
            var intervals=e.speed=="fast"?new[]{15,21,27,33,39,51}:e.speed=="quiet"?new[]{180,225,315,405,495,585}:new[]{60,75,105,135,165,195};
            var slots=new Dictionary<int,int>();
            var revision=new JArray();
            var body=new JArray();
            foreach(var n in e.nodes.Where(n=>n.bound || e.extra.Contains(n.id)))
            {
                string key=Comparable(n.name);
                int port=(int)raw[n.id]["port"],index;
                slots.TryGetValue(port,out index);
                if(index>=6 || key=="" || e.nodes.Count(x=>Comparable(x.name)==key)!=1) { e.issue="请排除重名节点或减少相同远端端口的节点。"; break; }
                slots[port]=index+1;
                cycles[n.id]=intervals[index]*1000;
                revision.Add(new JArray(n.id,key,port,intervals[index]));
                body.Add(new JArray(key,intervals[index]));
            }
            if(body.Count<1 || body.Count>24 || e.extra.Any(id=>e.nodes.All(n=>n.id!=id))) e.issue="请选择 1–24 个有效的观察目标。";
            if(e.issue!=null) { e.state="plan"; return e; }
            var script=Files.Resource("entry.txt").Replace("\r","").Trim();
            e.revision=SecretBox.Hex(script.Replace("}\n\nfunction addGroups","}function addGroups")+Files.Json(revision)).Substring(0,10);
            e.script="// PPM entry observation v1 · "+e.revision+"\n"+script.Replace("}\n\nfunction addGroups","}\nfunction addGroups")+
                "\nconst main = (config) => addGroups(config, "+Files.Json(body)+", \"PPM-"+e.revision+"-\");\n";
            return e;
        }
        void LoadEntries()
        {
            if(sampler!=null) { sampler.Dispose(); sampler=null; }
#if M6
            if(pendingCandidate!=null && pendingCandidate.IsCompleted)pendingCandidate=null;
#endif
            selected=null;
            plans.Clear(); accounts.Clear(); cycles.Clear();
            observations.Clear(); sockets.Clear(); candidates.Clear();
#if M6
            LoadCandidates();
#endif
            entryData=Files.Read(Local("entry-observations.json"));
            if(!entryData.HasValues) entryData=JObject.FromObject(new {version=1,settings=new {},caches=new {}});
            var list=new List<Source>();
            foreach(var row in Subs.Query("SELECT id,name,url_encrypted FROM subscriptions WHERE enabled=1 AND source_type='url'"))
            {
                var accountId=AccountKey(box.Open((string)row["url_encrypted"]));
                if(accountId==null) continue;
                var source=new Source{id=(string)row["id"],name=(string)row["name"]};
                accounts[source.id]=accountId;
                var options=entryData["settings"][accountId] as JObject;
                source.enabled=options!=null && (bool?)options["enabled"]==true;
                plans[source.id]=Plan(source);
                list.Add(source);
            }
            view.entries=list.ToArray();
            if(!testing && plans.Values.Any(e=>e.enabled && e.script!=null))
                sampler=new Timer(SampleEntries,null,100,100);
        }

        static string ClientDatabase()
        {
            var names=from directory in new[]{Environment.SpecialFolder.ApplicationData,Environment.SpecialFolder.LocalApplicationData}
                      from folder in new[]{@"ziyoumao\ziyoumao","ziyoumao"}
                      select Path.Combine(Environment.GetFolderPath(directory),folder,"database.sqlite");
            return names.FirstOrDefault(File.Exists);
        }
        static string ClientState(Entry plan,string accountId)
        {
            string file=ClientDatabase();
            if(file==null) return "missing";
            var root=Path.GetDirectoryName(file);
            var cfg=Files.Read(Path.Combine(root,"shared_preferences.json"))["flutter.config"];
            var current=(cfg as JObject ?? Files.Parse((string)cfg))["currentProfileId"];
            using(var db=new Database(file))
            {
                var row=db.One("SELECT url,overwrite_type,cast(script_id AS TEXT) script FROM profiles WHERE cast(id AS TEXT)=?",(string)current);
                if(row==null || AccountKey((string)row["url"],true)!=accountId) return "unmatched";
                string script=(string)row["script"];
                if((string)row["overwrite_type"]=="standard" && script==null) return "install";
                if((string)row["overwrite_type"]!="script" || !Regex.IsMatch(script ?? "","^[0-9]+$")) return "conflict";
                string code=File.ReadAllText(Path.Combine(root,"scripts",script+".js")).Replace("\r\n","\n").Trim();
                if(!code.StartsWith("// PPM entry observation v1")) return "conflict";
                return code==plan.script.Trim()?"watching":"outdated";
            }
        }
        void Inspect(JObject command,string id)
        {
            Require(plans.ContainsKey(id),"未找到对应订阅。");
            if((string)command["action"]=="saveEntry")
            {
                var speed=(string)command["speed"];
                bool enabled=(bool)command["enabled"];
                Require(new[]{"balanced","fast","quiet"}.Contains(speed),"无效的观察频率。");
                var prefs=(JObject)entryData["settings"];
                prefs[accounts[id]]=JObject.FromObject(new {speed,enabled,extra=command["extra"]});
                var draft=Plan(new Source{id=id,enabled=enabled});
                if(enabled && draft.issue!=null) { LoadEntries(); throw new UserError(draft.issue); }
                Files.Save(Local("entry-observations.json"),entryData);
                LoadEntries();
            }
            var e=plans[id];
            if(e.script!=null && e.enabled && !testing)
                try { e.state=ClientState(e,accounts[id]); } catch { e.state="unmatched"; }
#if M6
            string currentNetwork=NetworkId();
            foreach(var target in e.nodes)
            {
                string scope=CandidateScope(id,target.id,currentNetwork);
                target.observations=String.Join("、",savedCandidates.Where(row=>(string)row["scope"]==scope)
                    .Select(row=>String.Join(".",((string)row["ip"]).Split('.').Take(2))+".*.* "+CandidateStatus(row)));
            }
#else
            foreach(var target in e.nodes)
                if(candidates.ContainsKey(target.id)) target.observations=String.Join("、",candidates[target.id].Select(ip=>
                    String.Join(".",ip.Split('.').Take(2))+".*.* "+(verified.Contains(target.id+":"+ip)?"已验证":"待验证")));
#endif
            view.entry=e;
        }

        static int SingleProcess(string name)
        {
            var list=Process.GetProcessesByName(name);
            try { return list.Length==1?list[0].Id:0; }
            finally { foreach(var p in list) p.Dispose(); }
        }
        static bool Near(long time,long phase,int period)
        {
            return Math.Abs(Math.IEEERemainder(time-phase,period))<=1000;
        }
        internal static long Phase(List<Sample> samples,int period)
        {
            int best=0; long answer=0;
            var seen=new List<long>();
            foreach(var s in samples)
            {
                if(seen.Any(t=>Near(s.at,t,period))) continue;
                var slots=new HashSet<int>(samples.Where(t=>Near(t.at,s.at,period)).Select(t=>(int)Math.Round((double)(t.at-s.at)/period)));
                if(!slots.Any(i=>slots.Contains(i+1) && slots.Contains(i+2))) continue;
                seen.Add(s.at);
                if(slots.Count==best) answer=0;
                if(slots.Count>best) { best=slots.Count; answer=s.at; }
            }
            return answer;
        }

        void InspectSamples(Target[] targets,int port,long now)
        {
            var rows=observations[port];
            rows.RemoveAll(s=>now-s.at>targets.Max(t=>cycles[t.id])*6L);
            if(rows.Count>256) {rows.Clear();return;}
            var phases=targets.ToDictionary(t=>t.id,t=>Phase(rows,cycles[t.id]));
            if(phases.Values.Contains(0)) return;
            var hits=new Dictionary<string,List<long>>();
            foreach(var sample in rows.Where(s=>now-s.at>2000))
            {
                var due=targets.Where(t=>Near(sample.at,phases[t.id],cycles[t.id])).ToArray();
                if(due.Length!=1 || rows.Any(s=>s!=sample && Math.Abs(s.at-sample.at)<=2000)) continue;
                string key=due[0].id;
                string route=key+":"+sample.ip;
                if(!hits.ContainsKey(route)) hits[route]=new List<long>();
                if(hits[route].Any(at=>sample.at-at<cycles[key]-2000)) continue;
                hits[route].Add(sample.at);
                if(!candidates.ContainsKey(key)) candidates[key]=new HashSet<string>();
                if(candidates[key].Count<5) candidates[key].Add(sample.ip);
#if M6
                var saved=RecordCandidate(key,sample.ip,hits[route].Count,sample.at);
                if(saved!=null && hits[route].Count>=2 && !Fresh(saved) && now-((long?)saved["checked"]??0)>=300000)
                {
                    QueueCandidate(saved,key);
                }
#else
                if(hits[route].Count>=2 && !verified.Contains(route) &&
                    (!checkedAt.ContainsKey(route) || now-checkedAt[route]>=300000))
                {
                    checkedAt[route]=now;
                    try
                    {
                        if(VerifyCandidate(raw[key],sample.ip) && ClientState(plans[selected],accounts[selected])=="watching")
                            verified.Add(route);
                    }
                    catch { /* An inconclusive candidate must never change a live route. */ }
                    return;
                }
#endif
            }
        }

        // Use a disposable, job-owned listener for the candidate. Never write
        // a sampled address into a subscription or the live controller.
#if M6
        bool VerifyCandidate(JObject node,string address,CandidateResult test)
#else
        bool VerifyCandidate(JObject node,string address)
#endif
        {
            if(testing || !PublicAddress(IPAddress.Parse(address)) || String.IsNullOrWhiteSpace((string)node["sni"])) return false;
            var proxy=new JObject {{"type","trojan"},{"name","ppm-check"},{"server",address},{"port",node["port"]},
                {"password",node["password"]},{"sni",node["sni"]},{"skip-cert-verify",false}};
            return WithEntryCore(proxy,(pid,port)=>{
                string country=null;
                for(int i=0;i<2;i++)
                {
                    if(!EntryTable.Owns(pid,port)) return false;
                    var result=QueryExit(port,false);
                    var code=(string)result["country_code"];
                    if(String.IsNullOrEmpty(code) || (country!=null && code!=country)) return false;
                    country=code;
                }
#if M6
                test.country=country;
                string region=RegionFromName((string)node["name"]);
                return region=="ZZ" || region=="EU" || region==country;
#else
                string name=(string)node["name"];
                var expected=Regex.Match(name,@"(?:^|[\s|_\-\[【])([A-Z]{2})(?:$|[\s\d|_\-\]】])");
                if(expected.Success && expected.Groups[1].Value!="EU" && expected.Groups[1].Value!=country) return false;
                return true;
#endif
            });
        }

        T WithEntryCore<T>(JObject proxy,Func<int,int,T> check,string adapter=null)
        {
            string path=Local("entry-"+Guid.NewGuid().ToString("N"));
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            Directory.CreateDirectory(path);
            bool verified=false;
            try
            {
                var config=new JObject {
                    {"mixed-port",port},{"bind-address","127.0.0.1"},{"allow-lan",false},
                    {"proxies",new JArray(proxy)},{"rules",new JArray("MATCH,ppm-check")}};
                if(adapter!=null)config["interface-name"]=adapter;
                Files.Save(Path.Combine(path,"config.yaml"),config);
                using(var job=new WorkerJob(Path.Combine(root,@"runtime\mihomo.exe"),"-d \""+path+"\""))
                {
                    for(int i=0;i<30 && !EntryTable.Owns(job.ProcessId,port);i++) Thread.Sleep(100);
                    Require(EntryTable.Owns(job.ProcessId,port),"独立验证内核未启动，请检查本地端口。");
                    using(var worker=Process.GetProcessById(job.ProcessId))
                    {
                        // Acquire the process handle before closing the job. Opening it
                        // after termination can race with the worker releasing cache.db.
                        Require(worker.Handle!=IntPtr.Zero,"无法跟踪独立验证内核。");
                        T result;
                        bool exited;
                        try {result=check(job.ProcessId,port);}
                        finally {job.Dispose();exited=worker.WaitForExit(3000);}
                        Require(exited,"独立验证内核退出超时，已停止应用。");
                        verified=true;
                        return result;
                    }
                }
            }
            finally
            {
                // Preserve the validation error if cleanup also failed. A cache
                // lock alone must not turn a completed check into a failure.
                if(!ReleaseEntryDirectory(path) && verified)
                    throw new UserError("独立验证的临时配置仍被占用，未应用入口。请稍后重试。");
            }
        }

        void SampleEntries(object unused)
        {
            if(!Monitor.TryEnter(gate)) return;
            try
            {
                if(closed || sampler==null) return;
                long now=Files.Now;
                if(now>=nextPoll)
                {
                    nextPoll=now+1500;
                    var matches=plans.Values.Where(e=>e.enabled && e.script!=null && ClientState(e,accounts[e.id])=="watching").ToArray();
                    selected=matches.Length==1?matches[0].id:null;
                    owner=SingleProcess("ziyoumaoCore");
                    client=SingleProcess("ziyoumao");
                    string network=String.Join(",",NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up)
                        .SelectMany(n=>n.GetIPProperties().UnicastAddresses).Select(a=>a.Address.ToString()).OrderBy(a=>a));
                    string current=owner+"/"+client+"/"+selected+"/"+network;
#if M6
                    networkId=NetworkId();
                    current+="/"+networkId;
#endif
                    if(current!=identity) {identity=current;observations.Clear();sockets.Clear();candidates.Clear();verified.Clear();checkedAt.Clear();}
                }
#if M6
                FinishCandidate();
#endif
                if(selected==null || owner==0 || client==0) return;
                if(now-lastSample>5000 || now<lastSample) { observations.Clear(); sockets.Clear(); }
                lastSample=now;
                var targets=plans[selected].nodes.Where(t=>cycles.ContainsKey(t.id)).GroupBy(t=>(int)raw[t.id]["port"]).ToArray();
                string line=EntryTable.Read(owner,client,targets.Select(g=>g.Key).ToArray());
                if(!line.StartsWith("watching ")) {observations.Clear();sockets.Clear();return;}
                var visible=line.Substring(9).Split(new[]{','},StringSplitOptions.RemoveEmptyEntries);
                foreach(var item in visible.Where(item=>!sockets.Contains(item)))
                {
                    var parts=item.Split(':');
                    int port=Int32.Parse(parts[1]);
                    if(!PublicAddress(IPAddress.Parse(parts[2]))) continue;
                    if(!observations.ContainsKey(port)) observations[port]=new List<Sample>();
                    observations[port].Add(new Sample{at=now,ip=parts[2]});
                }
                sockets.Clear(); sockets.UnionWith(visible);
                if(nextPoll==now+1500)
                    foreach(var group in targets.Where(g=>observations.ContainsKey(g.Key))) InspectSamples(group.ToArray(),group.Key,now);
            }
            catch { selected=null; observations.Clear(); }
            finally { Monitor.Exit(gate); }
        }
    }
}
