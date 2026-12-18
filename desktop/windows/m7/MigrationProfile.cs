using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        static void NormalizeLegacyPools(JObject source)
        {
            var pools=source["ports"] as JObject;
            Require(pools!=null && pools.Count<=100 && new[]{1,2}.Contains((int?)source["version"]??1),"端口配置版本或数量不兼容。");
            foreach(var row in pools.Properties())
            {
                var item=row.Value as JObject;
                Require(item!=null,"旧端口配置无效。");
                var ids=item["nodeIds"] as JArray??new JArray((string)item["nodeId"]??"");
                Require(ids.Count>0 && ids.All(x=>x.Type==JTokenType.String && !String.IsNullOrWhiteSpace((string)x)),
                    "旧代理池存在未指定节点的监听器，请先在原管理端处理。");
                item["nodeIds"]=ids;
                item["nodeId"]=(string)ids[0];
                item["strategy"]=(string)item["strategy"]??(ids.Count>1?"fallback":"select");
                string protocol=(string)item["protocol"]??"Mixed";
                item["protocol"]=protocol=="MIXED"?"Mixed":protocol=="SOCKS"?"SOCKS5":protocol;
                item["enabled"]=(bool?)item["enabled"]??true;
            }
        }

        static Dictionary<int,int> MigrationPorts(JProperty[] pools)
        {
            var map=new Dictionary<int,int>();
            foreach(var row in pools)
            {
                int port=Int32.Parse(row.Name);
                Require(port>=17900 && port<=17999 || port>=17891 && port<=17893,
                    "存在非标准 Docker 端口，请先核对端口范围。");
                if(port>=17900)map.Add(port,29600+port-17900);
            }
            foreach(int port in pools.Select(p=>Int32.Parse(p.Name)).Where(p=>p<17900).OrderBy(p=>p))
                map.Add(port,Enumerable.Range(29600,100).Reverse().First(p=>!map.ContainsValue(p)));
            return map;
        }
        static string[] DatabaseFiles()
        {
            return Files.Parse(Files.Resource("schema.json")).Properties().Select(p=>p.Name+".sqlite").ToArray();
        }

        // Extract only flat, known regular files. Never resolve a path supplied by the tar.
        // The two original archives remain complete, including non-Windows metadata.
        static void ExtractManager(string folder,JObject manifest,SecretBox vault,string output)
        {
            var names=new HashSet<string>(DatabaseFiles().SelectMany(n=>new[]{n,n+"-wal",n+"-journal"})
                .Concat(new[]{"embedded-core.json","entry-sync.json","devices.json"}),StringComparer.Ordinal);
            long remaining=0;
            int trailer=0;
            FileStream target=null;
            try
            {
                foreach(var bytes in ReadVolume(folder,"data",vault,manifest))
                for(int offset=0;offset<bytes.Length;offset+=512)
                {
                    if(remaining>0)
                    {
                        if(target!=null)target.Write(bytes,offset,(int)Math.Min(512,remaining));
                        remaining-=Math.Min(512,remaining);
                        if(remaining==0 && target!=null){target.Dispose();target=null;}
                        continue;
                    }
                    if(bytes[offset]==0)
                    {
                        for(int i=offset;i<offset+512;i++)Require(bytes[i]==0,"冷备归档结尾无效。");
                        trailer++;
                        continue;
                    }
                    Require(trailer==0,"冷备归档包含异常尾部数据。");
                    Func<int,int,string> field=(start,len)=>Encoding.UTF8.GetString(bytes,offset+start,len).TrimEnd('\0',' ');
                    int sum=0;
                    for(int i=0;i<512;i++)sum+=i>=148 && i<156?32:bytes[offset+i];
                    Require(sum==Convert.ToInt32(field(148,8).Trim(),8),"冷备文件头校验失败。");
                    remaining=Convert.ToInt64(field(124,12).Trim(),8);
                    Require(remaining>=0 && remaining<=(long)manifest["data"]["bytes"],"归档成员长度异常。");
                    string name=field(0,100);
                    if(name.StartsWith("./",StringComparison.Ordinal))name=name.Substring(2);
                    if(name.StartsWith("data/",StringComparison.Ordinal))name=name.Substring(5);
                    Require(name!="updates/pending.json" && name!="update/pending.json","检测到旧部署仍有待处理更新。");
                    if(!names.Contains(name))continue;
                    Require((bytes[offset+156]==0 || bytes[offset+156]==48) && field(345,155)=="","数据文件必须为普通文件。");
                    Require(!name.EndsWith("-journal") || remaining==0,"检测到未完成的数据库回滚日志，请先恢复原部署。");
                    if(remaining>0)target=new FileStream(Path.Combine(output,name),FileMode.CreateNew,FileAccess.Write,FileShare.None);
                }
                Require(remaining==0 && trailer>=2,"管理器卷不完整。");
                foreach(var name in DatabaseFiles().Concat(new[]{"embedded-core.json"}))
                    Require(File.Exists(Path.Combine(output,name)),"冷备缺少 "+name+"。");
            }
            finally {if(target!=null)target.Dispose();}
        }

        static int PendingDevices(JObject devices)
        {
            if(!devices.HasValues)return 0;
            var rows=devices["bindings"] as JObject;
            Require((int?)devices["version"]==1 && rows!=null,"设备记录版本不兼容。");
            return rows.Properties().Count(p=>(bool?)p.Value["enabled"]==true || (string)p.Value["phase"]!="disconnected");
        }
        static Database CandidateDb(string folder,string name)
        {
            return new Database(Path.Combine(folder,name+".sqlite"),Files.Parse(Files.Resource("schema.json"))[name]);
        }

        // Old web sessions and API credentials are retained only in the encrypted cold backup.
        static void PrepareProfile(string folder,string original,string key)
        {
            var secret=new SecretBox(key);
            using(var db=CandidateDb(folder,"subscriptions"))
            {
                foreach(var snapshot in db.Query(@"SELECT a.content_hash,a.content_encrypted,a.node_count,
                    (SELECT count(*) FROM subscription_nodes n WHERE n.subscription_id=s.id AND n.active=1) actual
                    FROM subscriptions s LEFT JOIN subscription_snapshots a ON a.id=s.active_snapshot_id AND a.subscription_id=s.id
                    WHERE s.active_snapshot_id IS NOT NULL"))
                    Require((string)snapshot["content_hash"]!=null &&
                        SecretBox.Hex(secret.Open((string)snapshot["content_encrypted"]))==(string)snapshot["content_hash"] &&
                        (int)snapshot["node_count"]==(int)snapshot["actual"],"订阅快照摘要或有效节点数不匹配。");
            }
            var pools=(JObject)Files.Read(Path.Combine(folder,"pools.json"))["ports"];
            Require(PendingDevices(Files.Read(Path.Combine(original,"devices.json")))==0,
                "Docker 仍有设备绑定或恢复记录，请在原管理端处理后重新冷备。");
            using(var db=CandidateDb(folder,"proxy-sessions"))
                Require(db.One("SELECT 1 FROM proxy_sessions WHERE state!='ended' LIMIT 1")==null,"旧部署仍有未结束的代理会话。");
            using(var db=CandidateDb(folder,"sessions"))db.Query("DELETE FROM sessions");
            using(var db=CandidateDb(folder,"api-tokens"))db.Query("DELETE FROM api_tokens");
            using(var db=CandidateDb(folder,"browser-integrations"))
                foreach(var row in db.Query("SELECT port FROM roxy_bindings"))
                {
                    var p=pools[(string)row["port"]];
                    Require(p!=null && (string)p["strategy"]==Rotation,"浏览器绑定未指向会话轮换池。");
                }
            var routes=new JObject();
            var entry=Files.Read(Path.Combine(original,"entry-sync.json"))["accounts"] as JObject;
            var active=new HashSet<string>();
            using(var db=CandidateDb(folder,"subscriptions"))
            {
                foreach(var sub in db.Query("SELECT * FROM subscriptions WHERE enabled=1"))
                {
                    string accountId=AccountKey(secret.Open((string)sub["url_encrypted"]));
                    var hosts=entry==null || accountId==null || entry[accountId]==null?null:entry[accountId]["hosts"] as JObject;
                    var saved=new JObject();
                    foreach(var row in db.Query("SELECT id,raw_encrypted FROM subscription_nodes WHERE active=1 AND subscription_id=?",(string)sub["id"]))
                    {
                        string id=(string)row["id"];
                        active.Add(id);
                        if(hosts==null)continue;
                        var node=Files.Parse(secret.Open((string)row["raw_encrypted"]));
                        string host=Normal(node,"server"),sni=(string)node["sni"];
                        var record=hosts[host];
                        IPAddress ip;
                        if(Normal(node,"type")!="trojan" || String.IsNullOrWhiteSpace(sni) || !host.EndsWith(".freecatnodles.com",StringComparison.Ordinal)
                            || record==null || ((long?)record["verifiedAt"]??0)<=0 || (long)record["verifiedAt"]>Files.Now
                            || !IPAddress.TryParse((string)record["address"],out ip) || ip.GetAddressBytes().Length!=4 || !PublicAddress(ip))continue;
                        saved[id]=JObject.FromObject(new {host,sni,port=(int)node["port"],address=ip.ToString(),verifiedAt=(long)record["verifiedAt"]});
                    }
                    if(saved.HasValues)routes[accountId]=saved;
                }
            }
            if(routes.HasValues)WriteSealed(folder,"entry-routes.json",secret,new {version=1,accounts=routes});
            foreach(var pair in pools.Properties())
            {
                var p=pair.Value;
                var ids=p["nodeIds"].Values<string>().ToArray();
                string strategy=(string)p["strategy"];
                Require(new[]{"select","fallback","url-test","consistent-hashing","round-robin",Rotation}.Contains(strategy) &&
                    new[]{"Mixed","HTTP","SOCKS5"}.Contains((string)p["protocol"]) && p["enabled"].Type==JTokenType.Boolean &&
                    ids.Length<=64 && ids.Distinct().Count()==ids.Length && (strategy=="select"?ids.Length>=1:ids.Length>=2) &&
                    ids.All(active.Contains),"端口 "+pair.Name+" 存在失效节点、协议或策略冲突。");
                ValidateStrategyOptions(p["strategyOptions"] as JObject??new JObject());
                if(p["port"]!=null)p["port"]=Int32.Parse(pair.Name);
            }
            Files.Save(Path.Combine(folder,"pools.json"),new {version=2,ports=pools});
        }
        static void CleanScratch(string path)
        {
            Layout.Plain(path);
            foreach(string file in Directory.GetFiles(path))
            {
                Layout.Plain(file);
                File.Delete(file);
            }
            Directory.Delete(path);
        }
    }
}
