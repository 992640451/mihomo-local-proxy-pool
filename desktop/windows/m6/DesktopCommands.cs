using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // Internal UI requests share the mutation gate. They are not HTTP routes.
        internal Task<JObject> ToolAsync(JObject input)
        {
            return Task.Run(()=>{
                lock(gate)
                {
                    Require(!closed,"请重新打开桌面版。");
                    string action=(string)input["action"];
                    bool ok=false;
                    try
                    {
                        object result;
                        switch(action)
                        {
#if M7
                            case "entryPlan": case "entryReady": case "entryCapture": case "entryInspect":
                            case "entryVerify": case "entryApply":
                                result=RepairEntry(action,input);break;
                            case "pathDiagnostics": result=PathDiagnostics(input);break;
                            case "copySource":
                                string id=(string)input["id"];
                                Require(view.entries.Any(e=>e.id==id),"该订阅不支持复制地址。");
                                var source=Subs.One("SELECT url_encrypted FROM subscriptions WHERE id=? AND source_type='url'",id);
                                Require(source!=null,"该订阅已变化。");
                                string url=box.Open((string)source["url_encrypted"]);
                                Require(AccountKey(url)!=null,"该订阅不支持复制地址。");
                                result=new {url};break;
                            case "renameAlias": result=RenameAlias(input);break;
                            case "verifyDistribution": result=VerifyPort((int)input["port"],(int)input["attempts"]);break;
                            case "migrationCompare": case "migrationBackup": case "migrationReview":
                            case "migrationPrepare": case "migrationApprove": case "migrationExport":
                            case "migrationStatus": case "migrationRecord": case "migrationCheck":
                                result=MigrationCommand(action,input);break;
#endif
                            case "entryRecords": case "entryRetry": case "entryForget":
                                result=CandidateCommand(input);break;
                            case "profiles": result=ClientProfiles((string)input["file"]);break;
                            case "preview": result=PreviewSubscription(input);break;
                            case "repairPreview": result=RepairPlan((int)input["port"]);break;
                            case "health": case "runHealth": case "cancelHealth": case "healthSettings": case "history":
                                result=MonitoringCommand(input);break;
                            case "audit": case "clearAudit": result=AuditRows(input);break;
                            case "exportDiagnostics":
                                Diagnose();
                                result=new {version=Version,at=Files.Now,checks=view.checks,subscriptions=view.subscriptions.Length,
                                    nodes=view.nodes.Length,pools=ports.Count,devices=devices.Count,scheduled=view.scheduled};
                                break;
                            case "export": case "plan": case "apply":
                                result=Recovery(action,input,true);break;
                            default: throw new UserError("无法识别此操作。");
                        }
                        var answer=JObject.FromObject(result);
                        ok=true;
                        return answer;
                    }
                    finally {LogOperation(action,ok);}
                }
            });
        }
    }

    internal sealed partial class DesktopApp
    {
        async Task<JObject> Tool(object input,bool silent=false)
        {
            if(busy || quitting || session==null || state==null) return null;
            Working(true,silent);
            try
            {
                var result=await session.ToolAsync(JObject.FromObject(input));
                if(quitting)return null;
                if(!silent)Notice("操作完成");
                return result;
            }
            catch(Exception e){Notice(e is UserError ? e.Message : "操作失败，请检查文件、连接和存储空间。",true);return null;}
            finally {Working(false);if(quitting) Finish();}
        }

        void Details(string title,string value)
        {
            var box=new TextBox{Text=value,IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Top,Height=350};
            var window=new Window {Title=title,Owner=MainWindow,Width=650,SizeToContent=SizeToContent.Height,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
            var panel=Column(Title(title),HeadingRow(box),HeadingRow(Btn("关闭",()=>window.Close())));
            panel.Margin=new Thickness(24);
            window.Content=panel;
            ApplyTheme(window);
            modal=true;
            try {window.ShowDialog();}finally{modal=false;}
        }
        static string LocalTime(JToken value)
        {
            long ms=(long?)value ?? 0;
            return ms<=0 || ms>253402300799999L ? "—" : DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime.ToString("MM-dd HH:mm:ss");
        }
    }
}
