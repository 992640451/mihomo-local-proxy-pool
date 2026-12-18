using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // Executed once by the installed app after the original process releases
        // the profile. Reuse the launcher's deployment lock and crash journal.
        internal static int ActivateMigration(string[] args)
        {
            bool committed=false;
            try
            {
                int pid;
                Require(args[2]=="--wait" && Int32.TryParse(args[3],out pid) && pid>0 && !Layout.Sandbox,"无效的切换请求。");
                try
                {
                    using(var parent=Process.GetProcessById(Int32.Parse(args[3])))
                        Require(parent.WaitForExit(90000),"等待原桌面版退出超时。");
                }
                catch(ArgumentException){}
                bool acquired;
                using(var mutex=new Mutex(true,Layout.Instance+".Maintenance",out acquired))
                {
                    Require(acquired,"另一项维护操作正在进行。");
                    Deployment.EnsureIdle();
                    var release=Layout.Read().Current;
                    Require(release!=null && String.Equals(Layout.Files(release),AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),
                        StringComparison.OrdinalIgnoreCase),"请从当前已安装版本执行切换。");
                    Deployment.RecoverInterrupted();
                    string id=Layout.Identifier(args[1]),folder=MigrationFolder(id);
                    string current=Layout.Profile(release);
                    var approval=ReadSealed(folder,"approval.json",VaultKey(current));
                    Require((string)approval["id"]==id && (string)approval["current"]==release.Id &&
                        (long)approval["expires"]>Files.Now,"切换授权已经过期。");
                    File.Delete(Path.Combine(folder,"approval.json"));
                    var vault=VaultKey(folder);
                    var info=ReadManifest(folder,vault);
                    var plan=VerifiedPlan(folder,vault,info);
                    Require((string)approval["hash"]==(string)plan["hash"] &&
                        (string)approval["revision"]==DesktopRevision(current),"预检后的数据发生变化。");
                    ValidateOffline(info);
                    Deployment.Switch(null,false,_=>{},CandidateFolder(folder),(string)plan["hash"],()=>{
                        Require((long)approval["expires"]>Files.Now && Layout.Read().Current.Id==release.Id,"切换已过期，请重新预检。");
                        ValidateOffline(info);
                    });
                    committed=true;
                    Deployment.Open();
                }
                return 0;
            }
            catch(Exception error)
            {
                string message=committed?"切换已保存，请从桌面快捷方式重新打开应用。":
                    "切换未完成，未替换当前桌面数据。请重新打开桌面版检查冷备、端口和旧容器状态。";
                if(error is UserError)message+="\n"+error.Message;
                MessageBox.Show(message,"迁移与回退",MessageBoxButton.OK,MessageBoxImage.Warning);
                return 1;
            }
        }

        static readonly string[] ManualItems={"MuMu 接入和断开恢复","Roxy 浏览器与会话轮换","自由猫入口与订阅刷新","自动化客户端与新令牌","退出后无额外常驻进程"};
        long acceptanceSince;
        object MigrationStatus(JObject input)
        {
            int unreadable=0;
            var copies=new List<object>();
            if(Directory.Exists(MigrationHome))
            {
                Layout.Plain(MigrationHome);
                foreach(var folder in Directory.GetDirectories(MigrationHome))
                {
                    string id=Path.GetFileName(folder);
                    Guid guid;
                    if(!Guid.TryParseExact(id,"N",out guid))continue;
                    try
                    {
                        Layout.Plain(folder);
                        var manifest=ReadSealed(folder,"backup.json",VaultKey(folder));
                        copies.Add(new {id,created=(long)manifest["created"],prepared=File.Exists(Path.Combine(folder,"plan.json")),
                            size=((long)manifest["data"]["bytes"]+(long)manifest["core"]["bytes"]+1048575)/1048576});
                    }
                    catch {unreadable++;}
                }
            }
            var receipt=Files.Read(Local("migration-receipt.json"));
            var report=Files.Read(Local("acceptance.json"));
            string footprint=SecretBox.Hex(Files.Json(ports)+Files.Json(SourceIndex(Subs))+Files.Json(bindings)+Files.Json(importedRoutes));
            if((string)report["revision"]!=footprint)report=new JObject();
            if((string)input["action"]=="migrationRecord")
            {
                var items=input["items"].Values<int>().ToArray();
                Require((string)input["revision"]==footprint && items.Length==ManualItems.Length && items.All(n=>n>=0 && n<=3),
                    "配置有变化，请重新核对。");
                report=JObject.FromObject(new {revision=footprint,items,at=Files.Now});
                Files.Save(Local("acceptance.json"),report);
            }
            var listeners=new List<string>();
            foreach(var pool in Pools().Where(p=>p.enabled))
            {
                bool owned=CoreAlive() && EntryTable.Owns(process.Id,pool.port);
                var sample=Metrics.One(@"SELECT successes,created_at FROM observations WHERE kind='port' AND target_id=? AND created_at>=?
                    ORDER BY id DESC LIMIT 1",pool.port.ToString(),Math.Max(started,acceptanceSince));
                listeners.Add(pool.port+"    "+(owned?"本机内核持有":"端口归属异常")+"    "+(pool.stale?"节点失效":
                    sample==null?"当前配置尚未检测出口":(int)sample["successes"]>0?"最近出口查询成功":"最近出口查询失败"));
            }
            var previous=Layout.Read().Previous;
            return new {copies,unreadable,receipt,report,labels=ManualItems,revision=footprint,listeners,previous=previous==null?null:previous.Version,
                failed=view.subscriptions.Count(s=>s.failed),entries=importedRoutes.Count,bindings=bindings.Count};
        }
    }
}
