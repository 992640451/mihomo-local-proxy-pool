using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        static string DigestBytes(byte[] bytes)
        {
            using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
        }

        string CompareOnline()
        {
            var original=InspectDeployment(false);
            Require(original.All(c=>(string)c["State"]["Status"]=="running"),"请在旧部署正常运行时比对，或选择已有冷备。");
            var snapshot=Capture();
            Require(SourceStamp(InspectDeployment(false))==SourceStamp(original),"比对时原部署发生变化，请重新读取。");
            string scratch=Local("comparison-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                foreach(var name in DatabaseFiles().Concat(new[]{"embedded-core.json","devices.json"}))
                {
                    var item=snapshot["output"][name];
                    if(item==null && name=="devices.json")continue;
                    Require(item!=null,"在线副本缺少数据库或配置。");
                    byte[] bytes=Convert.FromBase64String((string)item["data"]);
                    Require(DigestBytes(bytes)==(string)item["sha"],"在线副本摘要不符。");
                    File.WriteAllBytes(Path.Combine(scratch,name),bytes);
                }
                return DifferenceReport(scratch,false);
            }
            finally {CleanScratch(scratch);}
        }

        static Dictionary<string,string> SourceIndex(Database db)
        {
            return db.Query(@"SELECT s.id,s.name,s.source_type,s.enabled,s.priority,s.refresh_interval_seconds,a.content_hash
                FROM subscriptions s LEFT JOIN subscription_snapshots a ON a.id=s.active_snapshot_id")
                .ToDictionary(row=>(string)row["id"],row=>SecretBox.Hex(Files.Json(row)));
        }

        static string PoolFingerprint(JToken item)
        {
            var opts=item["strategyOptions"] as JObject??new JObject();
            return Files.Json(new {protocol=item["protocol"],enabled=item["enabled"],strategy=item["strategy"],ids=item["nodeIds"],
                url=(string)opts["healthCheckUrl"]??HealthUrl,interval=(int?)opts["intervalSeconds"]??60,
                timeout=(int?)opts["timeoutMs"]??5000,tolerance=(int?)opts["toleranceMs"]??50,failures=(int?)opts["maxFailedTimes"]??3});
        }
        string DifferenceReport(string directory,bool candidate)
        {
            var rows=new List<string>();
            var data=Files.Read(Path.Combine(directory,candidate?"pools.json":"embedded-core.json"));
            NormalizeLegacyPools(data);
            var pools=(JObject)data["ports"];
            var source=candidate?Files.Read(Path.Combine(directory,"source-embedded-core.json"))["ports"] as JObject:pools;
            var map=MigrationPorts(source.Properties().ToArray());
            using(var db=new Database(Path.Combine(directory,"subscriptions.sqlite")))
            {
                var incoming=SourceIndex(db);
                var desktop=SourceIndex(Subs);
                int changed=incoming.Keys.Intersect(desktop.Keys).Count(id=>incoming[id]!=desktop[id]);
                int nodes=(int)db.One(@"SELECT COUNT(*) n FROM subscription_nodes n JOIN subscriptions s
                    ON n.subscription_id=s.id WHERE s.enabled=1 AND n.active=1")["n"];
                rows.Add("订阅    原部署 "+incoming.Count+"    桌面 "+desktop.Count+"    同 ID 内容或设置变化 "+changed);
                rows.Add("仅原部署 "+incoming.Keys.Except(desktop.Keys).Count()+"    仅桌面 "+desktop.Keys.Except(incoming.Keys).Count());
                rows.Add("可用节点    原部署 "+nodes+"    桌面 "+view.nodes.Length);
            }
            int active=PendingDevices(Files.Read(Path.Combine(directory,"devices.json")));
            using(var history=new Database(Path.Combine(directory,"proxy-sessions.sqlite")))
            using(var browsers=new Database(Path.Combine(directory,"browser-integrations.sqlite")))
            {
                int open=(int)history.One("SELECT COUNT(*) n FROM proxy_sessions WHERE state!='ended'")["n"];
                int bound=(int)browsers.One("SELECT COUNT(*) n FROM roxy_bindings")["n"];
                rows.Add("原部署    设备待处理 "+active+"    未结束会话 "+open+"    浏览器绑定 "+bound);
                rows.Add("当前桌面    设备待处理 "+devices.Count+"    未结束会话 "+sessions.Count+"    浏览器绑定 "+bindings.Count);
            }
            rows.Add("");
            rows.Add("代理池    原部署 "+map.Count+"    桌面 "+ports.Count);
            foreach(var item in map.OrderBy(p=>p.Key))
            {
                var record=pools[(candidate?item.Value:item.Key).ToString()];
                JObject existing;
                string change=!ports.TryGetValue(item.Value,out existing)?"新增":
                    PoolFingerprint(record)==PoolFingerprint(existing)?"策略与节点一致":"策略或节点变化";
                rows.Add(item.Key+" → "+item.Value+"    "+record["protocol"]+" · "+record["strategy"]+
                    " · "+record["nodeIds"].Count()+" 个节点    "+change);
            }
            foreach(int old in ports.Keys.Except(map.Values))
                rows.Add(old+"    仅桌面，切换后留在回退副本中");
            rows.Add("\n按订阅 ID、快照摘要和设置比对。地址、凭据、独立入口和别名不参与一致性判断。");
            return String.Join("\n",rows);
        }

        static void ValidateOffline(JObject manifest)
        {
            Require((string)manifest["stamp"]==SourceStamp(InspectDeployment(true)),
                "容器已重启、被重建或卷映射变化，请重新冷备。");
        }
        static string DesktopRevision(string directory)
        {
            var data=new JArray();
            foreach(string name in new[]{"desktop.json","pools.json","entry-routes.json","entry-observations.json"})
                data.Add(Files.Read(Path.Combine(directory,name)));
            using(var db=new Database(Path.Combine(directory,"subscriptions.sqlite")))
            {
                data.Add(JArray.FromObject(db.Query("SELECT * FROM subscriptions ORDER BY id")));
                data.Add(JArray.FromObject(db.Query("SELECT id,active,updated_at FROM subscription_nodes ORDER BY id")));
            }
            using(var db=new Database(Path.Combine(directory,"browser-integrations.sqlite")))
            {
                data.Add(JArray.FromObject(db.Query("SELECT * FROM roxy_bindings ORDER BY port")));
                data.Add(JArray.FromObject(db.Query("SELECT * FROM roxy_config")));
            }
            return SecretBox.Hex(Files.Json(data));
        }
        void CheckLocalIdle()
        {
            Require(devices.Count==0 && sessions.Count==0 && running.Count==0,"请先恢复桌面设备并结束代理和浏览器会话。");
            Require(api==null,"正式切换前请关闭桌面自动化 API。");
            FinishCandidate();
            Require(monitor==null && pendingCandidate==null,"后台检测尚未结束，请稍后再试。");
        }
        static string CandidateFolder(string folder){return Path.Combine(folder,"candidate");}

        static JObject PrepareMigration(string folder,SecretBox vault,JObject info)
        {
            ValidateOffline(info);
            string candidate=CandidateFolder(folder);
            Require(!Directory.Exists(candidate),"此冷备已有候选，请重新核对或生成新冷备。");
            string scratch=Path.Combine(folder,"extract-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                ExtractManager(folder,info,vault,scratch);
                var env=EffectiveSettings(info["source"][0]);
                Stage(scratch,candidate,null,env);
            }
            finally {CleanScratch(scratch);}
            ValidateOffline(info);
            var receipt=JObject.FromObject(new {backup=(string)info["id"],prepared=Files.Now,version=1});
            Files.Save(Path.Combine(candidate,"migration-receipt.json"),receipt);
            var plan=JObject.FromObject(new {id=info["id"],stamp=info["stamp"],prepared=receipt["prepared"],
                hash=Deployment.Inventory(candidate)});
            WriteSealed(folder,"plan.json",vault,plan);
            return plan;
        }
        static JObject VerifiedPlan(string folder,SecretBox vault,JObject info)
        {
            var plan=ReadSealed(folder,"plan.json",vault);
            Require((string)plan["id"]==(string)info["id"] && (string)plan["stamp"]==(string)info["stamp"] &&
                Deployment.Inventory(CandidateFolder(folder))==(string)plan["hash"],"候选配置已变化，请新建冷备。");
            return plan;
        }

        string reviewedId,reviewedHash,reviewedDesktop;
        long reviewExpiry;
        object MigrationCommand(string action,JObject input)
        {
            Require(!testing && !Layout.Sandbox,"隔离环境禁止访问正式迁移数据。");
            if(action=="migrationStatus" || action=="migrationRecord")return MigrationStatus(input);
            if(action=="migrationCompare")return new {report=CompareOnline()};
            if(action=="migrationCheck")
            {
                var ready=Pools().Where(CanProbe).ToArray();
                Require(ready.Length>0,"没有可检测的端口，请检查代理池和会话状态。");
                StartMonitoring(new string[0],ready,false);
                return new {count=ready.Length};
            }
            if(action=="migrationBackup")return new {id=BackupDeployment()};
            string id=Layout.Identifier((string)input["id"]);
            string folder=MigrationFolder(id);
            var vault=VaultKey(folder);
            var info=ReadManifest(folder,vault);
            if(action=="migrationExport")
            {
                ExportVolumes(folder,(string)input["file"],info,vault);
                return new {exported=true};
            }
            var plan=action=="migrationPrepare"?PrepareMigration(folder,vault,info):VerifiedPlan(folder,vault,info);
            string accountFile=Path.Combine(CandidateFolder(folder),"account.json");
            bool login=File.Exists(accountFile);
            if(action=="migrationApprove")
            {
                CheckLocalIdle();
                Require(reviewedId==id && reviewedHash==(string)plan["hash"] && reviewExpiry>Files.Now &&
                    reviewedDesktop==DesktopRevision(profile),"预检过期或当前配置有变化，请重新核对。");
                if(login)
                {
                    var candidate=CandidateFolder(folder);
                    var account=ReadSealed(candidate,"account.json",VaultKey(candidate));
                    Require(SecretBox.Matches(account,input),"原管理账号验证未通过，未切换。");
                }
                ValidateOffline(info);
                WriteSealed(folder,"approval.json",box,new {id,hash=reviewedHash,revision=reviewedDesktop,
                    current=Layout.Read().Current.Id,expires=Files.Now+300000});
                reviewedId=null;
                return new {approved=true};
            }
            var report=DifferenceReport(CandidateFolder(folder),true);
            ValidateOffline(info);
            reviewedId=id;
            reviewedDesktop=DesktopRevision(profile);
            reviewedHash=(string)plan["hash"];
            reviewExpiry=Files.Now+600000;
            return new {report,login,prepared=plan["prepared"]};
        }
    }
}
