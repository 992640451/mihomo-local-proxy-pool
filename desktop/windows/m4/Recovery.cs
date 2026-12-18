using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using Org.BouncyCastle.Crypto.Generators;

namespace ProxyPortManager
{
    internal sealed partial class SecretBox
    {
        static readonly byte[] Context=Encoding.UTF8.GetBytes("proxy-port-manager:recovery:v1");
        SecretBox(string password,byte[] salt)
        {
            if(password==null || password.Length<8 || password.Length>256 || salt.Length!=16) throw new UserError("请检查恢复口令和加密参数。");
            key=SCrypt.Generate(Encoding.UTF8.GetBytes(password),salt,16384,8,1,32);
        }
        internal static JObject EncryptRecovery(JObject payload,string password)
        {
            var salt=Random(16);
            var iv=Random(12);
            var bytes=Encoding.UTF8.GetBytes(Files.Json(payload));
            if(bytes.Length>24*1024*1024) throw new UserError("恢复内容超过 24 MiB。");
            var result=new SecretBox(password,salt).Transform(true,iv,bytes,Context);
            return JObject.FromObject(new {format="ppm-recovery",version=1,createdAt=Files.Now,
                kdf=new {name="scrypt",N=16384,r=8,p=1,salt=Convert.ToBase64String(salt)},
                cipher=new {name="aes-256-gcm",iv=Convert.ToBase64String(iv),tag=Convert.ToBase64String(result,bytes.Length,16),
                    data=Convert.ToBase64String(result,0,bytes.Length)}});
        }
        internal static JObject DecryptRecovery(JToken package,string password)
        {
            var k=package["kdf"];
            var c=package["cipher"];
            var iv=Convert.FromBase64String((string)c["iv"]);
            var tag=Convert.FromBase64String((string)c["tag"]);
            var bytes=Convert.FromBase64String((string)c["data"]);
            if((string)package["format"]!="ppm-recovery" || (int)package["version"]!=1 || (string)k["name"]!="scrypt" ||
                (int)k["N"]!=16384 || (int)k["r"]!=8 || (int)k["p"]!=1 || (string)c["name"]!="aes-256-gcm" ||
                iv.Length!=12 || tag.Length!=16 || bytes.Length>24*1024*1024) throw new UserError("恢复包格式无效。");
            var box=new SecretBox(password,Convert.FromBase64String((string)k["salt"]));
            return Files.Parse(Encoding.UTF8.GetString(box.Transform(false,iv,bytes.Concat(tag).ToArray(),Context)));
        }
    }

    internal sealed partial class Session
    {
        string planToken,baseline,planned;
        long expires;
        JObject ExportData()
        {
            var subs=new JArray();
            foreach(var row in Subs.Query("SELECT * FROM subscriptions ORDER BY created_at,id"))
            {
                string id=(string)row["id"];
                var snap=Subs.One("SELECT * FROM subscription_snapshots WHERE id=?",(string)row["active_snapshot_id"]);
                var nodes=Subs.Query("SELECT * FROM subscription_nodes WHERE subscription_id=? ORDER BY created_at,id",id)
                    .Select(n=>new {id=n["id"],stableKey=n["stable_key"],name=n["name"],raw=raw[(string)n["id"]],
                        active=(int)n["active"]==1,orphanedAt=n["orphaned_at"],createdAt=n["created_at"],updatedAt=n["updated_at"]});
                subs.Add(JObject.FromObject(new {id,name=row["name"],sourceType=row["source_type"],url=box.Open((string)row["url_encrypted"]),
                    enabled=(int)row["enabled"]==1,priority=row["priority"],refreshIntervalSeconds=row["refresh_interval_seconds"],
                    createdAt=row["created_at"],updatedAt=row["updated_at"],etag=row["etag"],lastModified=row["last_modified"],
                    lastAttemptAt=row["last_attempt_at"],lastSuccessAt=row["last_success_at"],lastError=row["last_error"],nodes,
                    snapshot=snap==null?null:new {id=snap["id"],content=box.Open((string)snap["content_encrypted"]),contentHash=snap["content_hash"],
                        format=snap["format"],nodeCount=snap["node_count"],createdAt=snap["created_at"]}}));
            }
            return JObject.FromObject(new {subscriptions=subs,ports=new {version=2,ports}});
        }

        void ImportSub(JToken s)
        {
            string id=(string)s["id"];
            var snap=s["snapshot"] as JObject;
            var url=(string)s["url"];
            if(url!=null) ValidateHealth(url);
            Require((int)s["refreshIntervalSeconds"]>=60 && (int)s["refreshIntervalSeconds"]<=604800,"订阅间隔无效。");
            Subs.Query("INSERT INTO subscriptions VALUES(?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",id,(string)s["name"],(string)s["sourceType"],
                box.Seal(url),(bool)s["enabled"],(int)s["priority"],(int)s["refreshIntervalSeconds"],(string)s["etag"],(string)s["lastModified"],
                snap==null?null:(string)snap["id"],(long?)s["lastAttemptAt"],(long?)s["lastSuccessAt"],(string)s["lastError"],(long)s["createdAt"],(long)s["updatedAt"]);
            if(snap!=null)
            {
                string content=(string)snap["content"];
                Require(SecretBox.Hex(content)==(string)snap["contentHash"] &&
                    (int)snap["nodeCount"]==s["nodes"].Count(n=>(bool)n["active"]),"订阅快照不一致。");
                Subs.Query("INSERT INTO subscription_snapshots VALUES(?,?,?,?,?,?,'ACTIVE',NULL,?)",(string)snap["id"],id,
                    box.Seal(content),(string)snap["contentHash"],(string)snap["format"],(int)snap["nodeCount"],(long)snap["createdAt"]);
            }
            foreach(var n in s["nodes"])
            {
                Require(n["raw"] is JObject && !String.IsNullOrWhiteSpace((string)n["raw"]["server"]) &&
                    (int)n["raw"]["port"]>0 && (int)n["raw"]["port"]<=65535,"无效的节点。");
                Subs.Query("INSERT INTO subscription_nodes VALUES(?,?,?,?,?,?,?,?,?)",(string)n["id"],id,(string)n["stableKey"],
                    (string)n["name"],box.Seal(Files.Json(n["raw"])),(bool)n["active"],(long?)n["orphanedAt"],(long)n["createdAt"],(long)n["updatedAt"]);
            }
        }

        static object Changes(IEnumerable<JToken> prior,IEnumerable<JToken> next)
        {
            var a=prior.ToDictionary(v=>(string)v["id"]);
            var b=next.ToDictionary(v=>(string)v["id"]);
            var modified=a.Keys.Intersect(b.Keys).Where(k=>!JToken.DeepEquals(a[k],b[k])).ToArray();
            return new {added=b.Keys.Except(a.Keys),deleted=a.Keys.Except(b.Keys),modified,unchanged=a.Keys.Intersect(b.Keys).Count()-modified.Length};
        }
        static IEnumerable<JToken> PortRows(JObject data)
        {
            return ((JObject)data["ports"]["ports"]).Properties().Select(p=>JObject.FromObject(new {id=p.Name,value=p.Value}));
        }
        object Recovery(string action,JObject input,bool desktopDialog=false)
        {
            string password=(string)input["password"];
            var current=ExportData();
            string revision=SecretBox.Hex(Files.Json(current));
            if(action=="export")
            {
                var encrypted=SecretBox.EncryptRecovery(JObject.FromObject(new {format="ppm-recovery-data",version=1,
                    appVersion=Version,createdAt=Files.Now,data=current}),password);
                encrypted["summary"]=JObject.FromObject(new {subscriptions=view.subscriptions.Length,nodes=raw.Count,ports=ports.Count});
                return encrypted;
            }
            var payload=SecretBox.DecryptRecovery(input["recoveryPackage"],password);
            Require((string)payload["format"]=="ppm-recovery-data" && (int)payload["version"]==1,"恢复包版本不支持。");
            var data=(JObject)payload["data"];
            var subs=(JArray)data["subscriptions"];
#if M6
            ValidateRecoverySubscriptions(subs);
            var mapping=MapRecoveryPorts(data,desktopDialog);
#endif
            var nodes=subs.SelectMany(s=>s["nodes"]).ToDictionary(n=>(string)n["id"]);
            var enabled=new HashSet<string>(subs.Where(s=>(bool)s["enabled"]).SelectMany(s=>s["nodes"]).Where(n=>(bool)n["active"]).Select(n=>(string)n["id"]));
            var next=((JObject)data["ports"]["ports"]).Properties().ToDictionary(p=>Int32.Parse(p.Name),p=>(JObject)p.Value);
            var errors=new List<string>();
            var missing=new JArray();
            var unavailable=new JArray();
            if(sessions.Count>0 || bindings.Count>0 || devices.Count>0) errors.Add("请先结束会话并解除设备和浏览器绑定。");
            if(next.Count>100 || subs.Count>1000 || nodes.Count>100000) errors.Add("数据超出范围。");
            foreach(var row in next)
            {
                int port=row.Key;
                var ids=row.Value["nodeIds"].Values<string>().ToArray();
#if M6
#if M7
                if(ids.Distinct().Count()!=ids.Length || ids.Length<((string)row.Value["strategy"]=="select"?1:2))
#else
                if(ids.Distinct().Count()!=ids.Length || ((string)row.Value["strategy"]=="select"?ids.Length!=1:ids.Length<2))
#endif
                    errors.Add("端口 "+port+" 的节点数量或顺序无效。");
                ValidateStrategyOptions(row.Value["strategyOptions"] as JObject??new JObject());
                if(Allowed(port) && (bool)row.Value["enabled"] && (!ports.ContainsKey(port) || !(bool)ports[port]["enabled"]))
                {
                    try {CheckFree(port);}
                    catch(UserError e){errors.Add(e.Message);}
                }
#endif
                var absent=ids.Where(id=>!nodes.ContainsKey(id)).ToArray();
                var disabled=ids.Where(id=>!enabled.Contains(id)).ToArray();
                if(absent.Length!=0) missing.Add(JObject.FromObject(new {port,nodeIds=absent}));
                if(disabled.Length!=0 && (bool)row.Value["enabled"]) unavailable.Add(JObject.FromObject(new {port,nodeIds=disabled}));
                if(!Allowed(port) || ids.Length<1 || ids.Length>64 || !new[]{"Mixed","HTTP","SOCKS5"}.Contains((string)row.Value["protocol"]) ||
                    !new[]{"select","fallback","url-test","consistent-hashing","round-robin",Rotation}.Contains((string)row.Value["strategy"]))
                    errors.Add("端口或策略不符合桌面版范围。");
            }
            bool ok=errors.Count==0 && missing.Count==0 && unavailable.Count==0;
            string digest=SecretBox.Hex(Files.Json(payload));
            if(action=="plan")
            {
                baseline=revision;
                planned=digest;
                expires=Files.Now+600000;
                planToken=ok?SecretBox.Token():null;
                var before=current["subscriptions"];
                return new {canApply=ok,planToken,expiresAt=expires,revision,subscriptions=subs.Count,nodes=nodes.Count,ports=next.Count,
#if M6
                    mapping,
#endif
                    missingNodes=missing,unavailableNodes=unavailable,errors,
                    changes=new {subscriptions=Changes(before,subs),nodes=Changes(before.SelectMany(s=>s["nodes"]),nodes.Values),
                        ports=Changes(PortRows(current),PortRows(data))}};
            }
            Require(ok && planToken!=null && planToken==(string)input["planToken"] && revision==baseline && digest==planned && expires>Files.Now,
                "预检已失效，或当前状态不允许应用。");
            planToken=null;
            foreach(var row in next.Where(r=>(bool)r.Value["enabled"]))
                if(!ports.ContainsKey(row.Key) || !(bool)ports[row.Key]["enabled"]) CheckFree(row.Key);
            var previous=ports.ToArray();
            try
            {
                Subs.Transaction(()=>{
                    Subs.Query("DELETE FROM subscriptions");
                    foreach(var sub in subs) ImportSub(sub);
                    ports.Clear();
                    foreach(var row in next) ports.Add(row.Key,row.Value);
                    LoadNodes();
                    Reload();
                    StagePoolCommit();
                });
            }
            catch
            {
                ports.Clear();
                foreach(var row in previous) ports.Add(row.Key,row.Value);
                LoadNodes();
                RestoreCore();
                throw;
            }
            try { ReplayPoolCommit(); }
            catch
            {
                StopCore();
                throw new UserError("恢复已提交，请检查存储并重新打开应用完成端口同步。");
            }
            probes.Clear();
            view.entry=null;
            LoadEntries();
            return new {subscriptions=subs.Count,nodes=nodes.Count,ports=ports.Count,reloaded=true,reloadRequired=false};
        }
    }
}
