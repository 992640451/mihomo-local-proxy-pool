using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        readonly Dictionary<string,JObject> raw=new Dictionary<string,JObject>();
        readonly HashSet<string> available=new HashSet<string>();
        JObject dns;
        Database Subs { get { return databases["subscriptions"]; } }
        const int MaxBytes=5*1024*1024;

        void LoadNodes()
        {
#if M6
            regionByName.Clear();
#endif
            raw.Clear();
            available.Clear();
            var list=new List<Node>();
            foreach(var row in Subs.Query(@"SELECT n.*,s.name provider,s.enabled FROM subscription_nodes n
                JOIN subscriptions s ON n.subscription_id=s.id ORDER BY s.priority DESC,s.created_at,n.rowid"))
            {
                string id=(string)row["id"];
                var node=Files.Parse(box.Open((string)row["raw_encrypted"]));
                raw.Add(id,node);
                if((int)row["active"]==0 || (int)row["enabled"]==0) continue;
                available.Add(id);
                list.Add(new Node{id=id,name=(string)node["name"],type=(string)node["type"],provider=(string)row["provider"],
                    providerId=(string)row["subscription_id"]});
            }
            view.nodes=list.ToArray();
#if M7
            foreach(var n in view.nodes)
            {
                n.code=RegionFor(n);
                n.country=(string)regions["info"][n.code]["country"];
            }
#endif
            LoadImportedRoutes();
#if M7
            LoadConfirmedEntries();
#endif
            dns=SubscriptionDns();
            view.subscriptions=Subs.Query(@"SELECT s.*,a.node_count FROM subscriptions s LEFT JOIN subscription_snapshots a
                ON a.id=s.active_snapshot_id ORDER BY priority DESC,created_at").Select(r=>new Subscription {
#if M6
                    intervalSeconds=(int)r["refresh_interval_seconds"],priority=(int)r["priority"],
#if M7
                    masked=(string)r["source_type"]=="url"?DisplaySource(box.Open((string)r["url_encrypted"])):"本地配置",
#endif
#endif
                    id=(string)r["id"],name=(string)r["name"],count=(int?)r["node_count"] ?? 0,enabled=(int)r["enabled"]==1,
                    remote=(string)r["source_type"]=="url",failed=(string)r["last_error"]!=null,updated=(long?)r["last_success_at"] ?? 0,
                    due=((long?)r["last_attempt_at"] ?? (long)r["created_at"])+(long)r["refresh_interval_seconds"]*1000
                }).ToArray();
        }

        internal static bool PublicAddress(IPAddress address)
        {
            if(address.IsIPv4MappedToIPv6) address=address.MapToIPv4();
            var ip=address.GetAddressBytes();
            if(ip.Length==16) return (ip[0]&224)==32;
            int a=ip[0],b=ip[1];
            return a!=0 && a!=10 && a!=127 && a<224 && !(a==169 && b==254) && !(a==172 && b>=16 && b<=31)
                && !(a==192 && b==168) && !(a==100 && b>=64 && b<=127) && !(a==198 && (b==18 || b==19));
        }
        static Uri ValidateHealth(string url)
        {
            Uri uri;
            Require(Uri.TryCreate(url,UriKind.Absolute,out uri) && (uri.Scheme=="http" || uri.Scheme=="https")
                && !uri.IsLoopback && uri.UserInfo.Length==0,"请使用公网 HTTP 或 HTTPS 地址。");
            IPAddress literal;
            if(IPAddress.TryParse(uri.Host,out literal)) Require(PublicAddress(literal),"地址不在公网。");
            return uri;
        }
        Func<string,string> fetch=Download;
        // Some desktop VPNs answer public DNS questions with synthetic
        // addresses. Resolve only the host via HTTPS and pin a public result.
        // Never send the subscription path or its token to a resolver.
        static Uri SubscriptionEndpoint(Uri uri)
        {
            if (uri.HostNameType!=UriHostNameType.Dns) return uri;
            var addresses=Dns.GetHostAddresses(uri.IdnHost);
            if (!addresses.Any(a=>{
                var b=a.GetAddressBytes();
                return b.Length==4 && b[0]==198 && (b[1]==18 || b[1]==19);
            })) return uri;
            Require(uri.Scheme=="https","虚拟 DNS 环境需要 HTTPS 订阅。");
            foreach (string resolver in new[]{"https://cloudflare-dns.com/dns-query","https://dns.google/resolve"})
            {
                try
                {
                    var query=(HttpWebRequest)WebRequest.Create(resolver+"?type=A&name="+Uri.EscapeDataString(uri.IdnHost));
                    query.Proxy=null;
                    query.AllowAutoRedirect=false;
                    query.Accept="application/dns-json";
                    query.Timeout=query.ReadWriteTimeout=5000;
                    using(var response=(HttpWebResponse)query.GetResponse())
                    using(var input=new StreamReader(response.GetResponseStream()))
                    {
                        if(response.StatusCode!=HttpStatusCode.OK) continue;
                        var chars=new char[65536];
                        int length=input.ReadBlock(chars,0,chars.Length);
                        if(length==chars.Length) continue;
                        var answers=Files.Parse(new string(chars,0,length))["Answer"] as JArray;
                        if(answers==null) continue;
                        foreach(var row in answers)
                        {
                            IPAddress address;
                            if((int?)row["type"]==1 && IPAddress.TryParse((string)row["data"],out address)
                                && address.GetAddressBytes().Length==4 && PublicAddress(address))
                                return new UriBuilder(uri){Host=address.ToString()}.Uri;
                        }
                    }
                }
                catch(WebException e) { if(e.Response!=null) e.Response.Dispose(); }
                catch(IOException) {}
                catch(Newtonsoft.Json.JsonException) {}
            }
            throw new UserError("虚拟 DNS 环境下无法解析订阅域名，请检查网络。");
        }
        static string Download(string url)
        {
            for(int i=0;i<5;i++)
            {
                var uri=ValidateHealth(url);
                var endpoint=SubscriptionEndpoint(uri);
                var request=(HttpWebRequest)WebRequest.Create(endpoint);
                if(endpoint!=uri) request.Host=uri.Authority;
                request.Proxy=null;
                request.AllowAutoRedirect=false;
                request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
                request.KeepAlive=false;
                request.Timeout=request.ReadWriteTimeout=18000;
                request.UserAgent="mihomo/1.19.28";
                request.Accept="application/yaml,text/yaml,text/plain,*/*";
                // Validate the actual TCP destination, including after every redirect.
                request.ServicePoint.BindIPEndPointDelegate=(point,ep,retry)=>{
                    if(!PublicAddress(ep.Address)) throw new UserError("拒绝从本地或保留地址读取订阅。");
                    return null;
                };
                using(var result=(HttpWebResponse)request.GetResponse())
                {
                    if((int)result.StatusCode>=300)
                    {
                        var target=new Uri(uri,result.Headers["Location"]);
                        Require(uri.Scheme!="https" || target.Scheme=="https","拒绝不安全的重定向。");
                        url=target.AbsoluteUri;
                        continue;
                    }
                    using(var input=result.GetResponseStream())
                    using(var output=new MemoryStream())
                    {
                        var bytes=new byte[16384];
                        int count;
                        while((count=input.Read(bytes,0,bytes.Length))!=0)
                        {
                            Require(output.Length+count<=MaxBytes,"订阅超过 5 MB。");
                            output.Write(bytes,0,count);
                        }
                        return Encoding.UTF8.GetString(output.ToArray()).TrimStart('\uFEFF');
                    }
                }
            }
            throw new UserError("重定向次数过多。");
        }

        static JObject ParseDocument(string text)
        {
            Require(Encoding.UTF8.GetByteCount(text)<=MaxBytes,"订阅超过 5 MB。");
            // Bound recursion before materializing untrusted YAML. Do not expand aliases.
            var parser=new Parser(new StringReader(text));
            int depth=0;
            while(parser.MoveNext())
            {
                if(parser.Current is MappingStart || parser.Current is SequenceStart) depth++;
                if(parser.Current is MappingEnd || parser.Current is SequenceEnd) depth--;
                Require(depth<=48 && !(parser.Current is AnchorAlias),"请展开 YAML 别名并检查嵌套深度。");
            }
            var doc=new DeserializerBuilder().WithDuplicateKeyChecking().WithAttemptingUnquotedStringTypeDeserialization()
                .Build().Deserialize<object>(text);
            return JObject.FromObject(doc);
        }

        // Restrict provider DNS to exact node names owned by that subscription.
        // Resolve and pin only public IPv4 TCP resolvers. Never copy global rules.
        JObject SubscriptionDns()
        {
            var policies=new Dictionary<string,JObject>();
            foreach(var row in Subs.Query(@"SELECT s.id,a.content_encrypted FROM subscriptions s
                JOIN subscription_snapshots a ON a.id=s.active_snapshot_id WHERE s.enabled=1"))
            {
                var text=box.Open((string)row["content_encrypted"]);
                if(!text.Contains("nameserver-policy")) continue;
                var section=ParseDocument(text)["dns"] as JObject;
                if(section!=null && (bool?)section["enable"]==true && section["nameserver-policy"] is JObject)
                    policies[(string)row["id"]]=(JObject)section["nameserver-policy"];
            }
            if(policies.Count==0) return null;
            var rules=new JObject();
            var cache=new Dictionary<string,IPAddress>();
            foreach(var group in view.nodes.GroupBy(n=>Normal(raw[n.id],"server").TrimEnd('.')))
            {
                string host=group.Key;
                JObject policy;
                if(group.Select(n=>n.providerId).Distinct().Count()!=1 || !policies.TryGetValue(group.First().providerId,out policy)
                    || !host.Contains(".") || Uri.CheckHostName(host)!=UriHostNameType.Dns) continue;
                var value=policy[host];
                for(string suffix=host;value==null && suffix.Contains(".");suffix=suffix.Substring(suffix.IndexOf('.')+1))
                {
                    value=policy["+."+suffix];
                    if(value==null && suffix==host.Substring(host.IndexOf('.')+1)) value=policy["*."+suffix];
                }
                if(value==null) continue;
                var valid=new JArray();
                foreach(var item in (value as JArray ?? new JArray(value)).Take(4))
                {
                    var match=Regex.Match(item.ToString(),@"^tcp://([a-z0-9.-]+)(?::(\d{1,5}))?$",RegexOptions.IgnoreCase);
                    if(!match.Success) continue;
                    int port=match.Groups[2].Success?Int32.Parse(match.Groups[2].Value):53;
                    if(port<1 || port>65535) continue;
                    var name=match.Groups[1].Value;
                    IPAddress ip;
                    if(!IPAddress.TryParse(name,out ip) && !cache.TryGetValue(name,out ip) && cache.Count<32 && name.Contains("."))
                    {
                        try
                        {
                            var lookup=Dns.GetHostAddressesAsync(name);
                            if(lookup.Wait(1500)) ip=lookup.Result.FirstOrDefault(x=>x.GetAddressBytes().Length==4 && PublicAddress(x));
                        }
                        catch {ip=null;}
                        cache[name]=ip;
                    }
                    if(ip!=null && ip.GetAddressBytes().Length==4 && PublicAddress(ip)) valid.Add("tcp://"+ip+":"+port);
                }
                if(valid.Count>0) rules[host]=valid;
            }
            if(!rules.HasValues) return null;
            return new JObject {{"enable",true},{"ipv6",true},{"nameserver",new JArray("system")},{"nameserver-policy",rules}};
        }

        static string Normal(JObject n,string key) { return ((string)n[key] ?? "").Trim().ToLowerInvariant(); }
        void Activate(string id,string content)
        {
            var nodes=ParseDocument(content)["proxies"] as JArray;
            Require(nodes!=null && nodes.Count>0 && nodes.Count<=5000,"请提供包含 1–5000 个节点的 proxies 数组。");
            var keys=new HashSet<string>();
            string snapshot=Guid.NewGuid().ToString();
            long now=Files.Now;
            Subs.Query("UPDATE subscription_snapshots SET status='SUPERSEDED' WHERE subscription_id=?",id);
            Subs.Query("INSERT INTO subscription_snapshots VALUES(?,?,?,?,?,?,'ACTIVE',NULL,?)",
                snapshot,id,box.Seal(content),SecretBox.Hex(content),"mihomo-yaml",nodes.Count,now);
            Subs.Query("UPDATE subscription_nodes SET active=0,orphaned_at=?,updated_at=? WHERE subscription_id=?",now,now,id);
            for(int i=0;i<nodes.Count;i++)
            {
                var n=(JObject)nodes[i];
                string name=((string)n["name"] ?? "").Trim();
                int port;
                Require(name.Length>0 && Normal(n,"type")!="" && Normal(n,"server")!="" &&
                    Int32.TryParse(Normal(n,"port"),out port) && port>0 && port<=65535,"请检查第 "+(i+1)+" 个节点。");
                var identity=String.Join("|",new[]{"uuid","id","username","public-key","peer","client-fingerprint"}.Select(k=>Normal(n,k)).Where(v=>v!=""));
                var key=String.Join("|",Normal(n,"type"),Normal(n,"server"),Normal(n,"port"),identity);
                if(keys.Contains(key)) key+="|duplicate:"+SecretBox.Hex(name).Substring(0,12);
                if(keys.Contains(key)) key+="|index:"+i;
                keys.Add(key);
                var old=Subs.One("SELECT id FROM subscription_nodes WHERE subscription_id=? AND stable_key=?",id,key);
                string encrypted=box.Seal(Files.Json(n));
                if(old==null)
                    Subs.Query("INSERT INTO subscription_nodes VALUES(?,?,?,?,?,1,NULL,?,?)",
                        SecretBox.Hex(id+"\0"+key).Substring(0,24),id,key,name,encrypted,now,now);
                else Subs.Query("UPDATE subscription_nodes SET name=?,raw_encrypted=?,active=1,orphaned_at=NULL,updated_at=? WHERE id=?",
                    name,encrypted,now,(string)old["id"]);
            }
            Subs.Query("UPDATE subscriptions SET active_snapshot_id=?,last_attempt_at=?,last_success_at=?,last_error=NULL,updated_at=? WHERE id=?",
                snapshot,now,now,now,id);
        }

        // A provider may rotate the server on every download, changing the
        // endpoint-based ID. Never infer a replacement from a name alone.
        void FollowServerChanges(string subscription,Node[] previous,Dictionary<int,JObject> originals)
        {
            var before=previous.Where(n=>n.providerId==subscription).ToLookup(n=>n.name);
            var after=view.nodes.Where(n=>n.providerId==subscription).ToLookup(n=>n.name);
            var replacements=new Dictionary<string,string>();
            foreach(var group in before)
            {
                if(group.Count()!=1 || after[group.Key].Count()!=1) continue;
                string oldId=group.Single().id, nextId=after[group.Key].Single().id;
                if(available.Contains(oldId) || !raw.ContainsKey(oldId)) continue;
                var expected=(JObject)raw[oldId].DeepClone();
                expected["server"]=raw[nextId]["server"].DeepClone();
                if(JToken.DeepEquals(expected,raw[nextId])) replacements.Add(oldId,nextId);
            }
            if(replacements.Count==0) return;
            foreach(var pool in Pools())
            {
                var ids=pool.ids.Select(id=>replacements.ContainsKey(id)?replacements[id]:id).ToArray();
                if(ids.SequenceEqual(pool.ids) || ids.Distinct().Count()!=ids.Length || sessions.ContainsKey(pool.port)) continue;
                originals.Add(pool.port,ports[pool.port]);
                var updated=(JObject)ports[pool.port].DeepClone();
                updated["nodeIds"]=new JArray(ids);
                updated["nodeId"]=ids[0];
                ports[pool.port]=updated;
            }
        }

        HashSet<string> SubscriptionNodeIds(string id)
        {
            // Include nodes retired by a refresh that may still be assigned to a pool.
            return new HashSet<string>(Subs.Query("SELECT id FROM subscription_nodes WHERE subscription_id=?",id)
                .Select(row=>(string)row["id"]));
        }

        void RemoveSubscriptionNodes(HashSet<string> removed,Dictionary<int,JObject> originals)
        {
            foreach(var pool in Pools())
            {
                var ids=pool.ids.Where(id=>!removed.Contains(id)).ToArray();
                if(ids.Length==pool.ids.Length) continue;
                int port=pool.port;
                Require(!sessions.ContainsKey(port),"请先结束端口 "+port+" 的代理会话。");
                Require(!bindings.ContainsKey(port) && !devices.Bound(port),"请先解除端口 "+port+" 的设备或浏览器绑定。");
#if M7
                Require(!reconnects.Values.Any(p=>p.port==port),"请先取消端口 "+port+" 的排队接入。");
#endif
                originals.Add(port,ports[port]);
                if(ids.Length==0)
                {
                    ports.Remove(port);
                    continue;
                }
                var updated=(JObject)ports[port].DeepClone();
                updated["nodeIds"]=new JArray(ids);
                updated["nodeId"]=ids[0];
                if(ids.Length==1)
                {
                    // A session pool must not start forwarding without a session.
                    if(pool.strategy==Rotation) updated["enabled"]=false;
                    updated["strategy"]="select";
                }
                ports[port]=updated;
            }
        }

        void Subscription(JObject input,string previewContent=null)
        {
            string action=(string)input["action"],id=(string)input["id"],name=((string)input["name"] ?? "").Trim();
            bool create=action=="import", patch=action=="patchSubscription";
            bool refresh=action=="refreshSubscription" || (patch && input["url"]!=null);
            if(create) id=Guid.NewGuid().ToString();
            else Require(view.subscriptions.Any(s=>s.id==id),"订阅不存在。");
            if(create || action=="renameSubscription" || input["name"]!=null) Require(name.Length>0 && name.Length<=128,"请填写有效的订阅名称。");
            var used=SubscriptionNodeIds(id);
            if((action=="enableSubscription" || patch) && (bool?)input["enabled"]==false)
                Require(!Pools().Any(p=>p.ids.Any(used.Contains)),"请先移除引用此订阅的代理池。");
            if(refresh || patch && previewContent!=null) Require(!sessions.Values.Any(s=>used.Contains(s.nodeId)),"请先结束使用该订阅的会话。");
            bool reloaded=false;
            var previous=view.nodes;
            var originals=new Dictionary<int,JObject>();
            try
            {
                string source=((string)input["source"] ?? "").Trim();
                string url=refresh ? (string)input["url"] ?? box.Open((string)Subs.One("SELECT url_encrypted FROM subscriptions WHERE id=?",id)["url_encrypted"]) :
                    source.StartsWith("http://",StringComparison.OrdinalIgnoreCase)||source.StartsWith("https://",StringComparison.OrdinalIgnoreCase) ? source : null;
                if(refresh) Require(url!=null,"本地订阅无需在线刷新。");
#if M6
                if(url!=null && (create || patch))
                {
                    ValidateHealth(url);
                    Require(!Subs.Query("SELECT url_encrypted FROM subscriptions WHERE id<>? AND source_type='url'",id)
                        .Any(r=>box.Open((string)r["url_encrypted"])==url),"这个地址已经导入，请直接编辑原订阅。");
                }
#endif
                string content=previewContent ?? (url!=null ? fetch(url) : source);
                Subs.Transaction(()=>{
                    if(create) Subs.Query(@"INSERT INTO subscriptions(id,name,source_type,url_encrypted,created_at,updated_at)
                        VALUES(?,?,?,?,?,?)",id,name,url==null?"inline":"url",box.Seal(url),Files.Now,Files.Now);
                    if(create || refresh || (patch && previewContent!=null)) Activate(id,content);
                    else if(action=="removeSubscription")
                    {
                        RemoveSubscriptionNodes(used,originals);
                        Subs.Query("DELETE FROM subscriptions WHERE id=?",id);
                    }
                    else if(action=="renameSubscription") Subs.Query("UPDATE subscriptions SET name=?,updated_at=? WHERE id=?",name,Files.Now,id);
                    else if(!patch) Subs.Query("UPDATE subscriptions SET enabled=?,updated_at=? WHERE id=?",(bool)input["enabled"],Files.Now,id);
                    if(create || patch)
                    {
                        int? priority=(int?)input["priority"],interval=(int?)input["refreshIntervalSeconds"];
                        Require(!(priority>10000 || priority< -10000 || interval<60 || interval>604800),"订阅参数无效。");
                        Subs.Query(@"UPDATE subscriptions SET name=coalesce(?,name),priority=coalesce(?,priority),
                            refresh_interval_seconds=coalesce(?,refresh_interval_seconds),enabled=coalesce(?,enabled),updated_at=? WHERE id=?",
                            (string)input["name"],priority,interval,(bool?)input["enabled"],Files.Now,id);
                        if(patch && refresh) Subs.Query("UPDATE subscriptions SET source_type='url',url_encrypted=? WHERE id=?",box.Seal(url),id);
                    }
                    LoadNodes();
                    if(action=="refreshSubscription" && input["url"]==null)
                        FollowServerChanges(id,previous,originals);
                    if(originals.Count>0) StagePoolCommit();
                    reloaded=true;
                    Reload();
                });
            }
            catch
            {
                foreach(var pair in originals) ports[pair.Key]=pair.Value;
                if(refresh) Subs.Query("UPDATE subscriptions SET last_attempt_at=?,last_error='刷新失败' WHERE id=?",Files.Now,id);
                LoadNodes();
                if(reloaded) RestoreCore();
                throw;
            }
            if(originals.Count>0)
            {
                try { ReplayPoolCommit(); }
                catch
                {
                    StopCore();
                    throw new UserError("订阅变更已保存，请检查存储并重新打开应用完成端口同步。");
                }
            }
            view.entry=null;
            probes.Clear();
            LoadEntries();
        }
    }
}
