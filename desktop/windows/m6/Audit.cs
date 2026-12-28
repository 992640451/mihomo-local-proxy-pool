using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        static readonly Dictionary<string,string> descriptions=new Dictionary<string,string>{
            {"settings","更新设置"},{"forget","取消记住登录"},{"diagnose","运行诊断"},{"rehearse","迁移演练"},
            {"connect","接入设备"},{"disconnect","断开设备"},{"verifyVpn","验证整机模式"},
            {"import","导入订阅"},{"refreshSubscription","刷新订阅"},{"patchSubscription","编辑订阅"},
            {"enableSubscription","切换订阅状态"},{"removeSubscription","删除订阅"},{"refreshAll","刷新全部订阅"},
            {"applyPreview","保存预览订阅"},{"preview","解析订阅"},{"profiles","读取客户端列表"},
            {"savePool","保存代理池"},{"removePool","删除代理池"},{"repairPool","修复节点"},{"probe","查询出口"},
            {"begin","开始会话"},{"end","结束会话"},{"roxyConnect","配置浏览器"},{"bind","绑定浏览器"},
            {"unbind","解除绑定"},{"openBrowser","启动浏览器"},{"saveEntry","设置入口观察"},
            {"entryRetry","复验入口"},{"entryForget","删除入口记录"},{"api","切换本机接口"},
            {"token","新建令牌"},{"revoke","撤销令牌"},{"runHealth","启动检测"},{"cancelHealth","请求取消检测"},
            {"finishHealth","批量检测结果"},{"scheduledHealth","定时检测结果"},{"healthSettings","更新检测参数"},
            {"exportDiagnostics","生成诊断报告"},{"export","生成加密备份"},{"plan","预检恢复包"},{"apply","恢复配置"},
#if M7
            {"entryRenew","确认入口证书并复测"},
            {"entryAutoRenew","自动更新已信任的入口证书并复测"},
            {"entrySmartOn","开启节点智能自动模式"},{"entrySmartOff","关闭节点智能自动模式"},
            {"entrySmartRenew","智能自动验证新证书和公钥"},
            {"entryCapture","采集选定节点入口"},{"entryInspect","检查入口连接与证书"},
            {"entryVerify","独立验证入口"},{"entryApply","应用入口并复测"},{"entryRollback","恢复原入口"},
            {"queueLight","安排清理后接入"},{"cancelLight","取消接入"},{"appearance","修改外观"},
            {"pathDiagnostics","设备网络诊断"},{"verifyLight","验证轻量代理"},{"copySource","复制订阅地址"},{"renameAlias","重命名代理"},{"verifyDistribution","验证出口分布"},
            {"migrationCompare","对比 Docker 副本"},{"migrationBackup","创建双卷冷备"},{"migrationPrepare","生成候选配置"},
            {"migrationReview","核对迁移清单"},{"migrationApprove","确认切换桌面数据"},{"migrationExport","提取冷备"},
            {"migrationRecord","更新接替验收记录"},{"migrationCheck","发起逐池验收"},
#endif
            {"autoRefresh","定时刷新订阅"}};
        bool logUnavailable;
        void LogOperation(string action,bool ok)
        {
            string label;
            if(action==null || !descriptions.TryGetValue(action,out label))return;
            WriteEvent("desktop","desktop."+action,label,ok);
        }
        void WriteEvent(string actor,string action,string label,bool ok)
        {
            try
            {
                var db=databases["audit"];
                db.Query(@"INSERT INTO audit_events(event_id,created_at,actor,action,outcome,message) VALUES(?,?,?,?,?,?)",
                    Guid.NewGuid().ToString(),Files.Now,actor,action,ok?"success":"failure",label);
                db.Query("DELETE FROM audit_events WHERE id<=(SELECT id FROM audit_events ORDER BY id DESC LIMIT 1 OFFSET 5000)");
            }
            catch {logUnavailable=true;}
        }
        object AuditRows(JObject input)
        {
            var db=databases["audit"];
            if((string)input["action"]=="clearAudit")db.Query("DELETE FROM audit_events");
            int offset=Math.Max(0,(int?)input["offset"]??0);
            string outcome=(string)input["outcome"]??"",query=(string)input["query"]??"";
            var rows=db.Query(@"SELECT created_at,action,outcome,message,CASE WHEN actor LIKE 'api:%' THEN 'API' ELSE '本机' END AS source
                FROM audit_events WHERE (?='' OR outcome=?) AND (instr(action,?)>0 OR instr(message,?)>0)
                ORDER BY id DESC LIMIT 51 OFFSET ?",outcome,outcome,query,query,offset);
            return new {rows=rows.Take(50),more=rows.Count>50,logUnavailable};
        }
    }
    internal sealed partial class DesktopApp
    {
        JObject auditData;
        string auditQuery="";
        int auditFilter,auditOffset;
        async void RefreshAudit(bool clear=false)
        {
            var result=await Tool(new {action=clear?"clearAudit":"audit",offset=auditOffset,
                outcome=new[]{"","success","failure"}[auditFilter],query=auditQuery});
            if(result==null || page!=9)return;
            auditData=result;
            Render();
        }
        void AuditPage()
        {
            toolbar.Children.Add(Btn("刷新",()=>RefreshAudit()));
            toolbar.Children.Add(Btn("清空记录",()=>{
                if(!Confirm("清空本机全部操作记录？此操作无法撤销。"))return;
                auditOffset=0;RefreshAudit(true);
            }));
            var filter=new ComboBox{ItemsSource=new[]{"全部结果","成功","失败"},SelectedIndex=auditFilter};
            var keyword=new TextBox{Text=auditQuery,MaxLength=80};
            body.Children.Add(Card(Column(Detail("按操作名称或动作代码查找。最多保留 5000 条，不记录请求正文。"),
                Row(keyword,filter,Btn("查找",()=>{auditFilter=filter.SelectedIndex;auditQuery=keyword.Text.Trim();auditOffset=0;RefreshAudit();})))));
            if(auditData==null)return;
            if((bool)auditData["logUnavailable"])body.Children.Add(Text("本次运行有记录未写入，请检查磁盘。",14,Orange));
            var previous=Btn("上一页",()=>{auditOffset-=50;RefreshAudit();});
            previous.IsEnabled=auditOffset>0;
            var next=Btn("下一页",()=>{auditOffset+=50;RefreshAudit();});
            next.IsEnabled=(bool)auditData["more"];
            var list=Column(Row(Title("第 "+(auditOffset/50+1)+" 页"),previous,next));
            if(!auditData["rows"].Any())list.Children.Add(Detail("没有符合条件的操作记录。"));
            foreach(var r in auditData["rows"])
            {
                bool ok=(string)r["outcome"]=="success";
                list.Children.Add(Row(Detail(LocalTime(r["created_at"])+"    "+r["source"]+"    "+r["message"]+"    "+r["action"]),
                    Text(ok?"成功":"失败",13,ok?Green:Orange)));
            }
            body.Children.Add(Card(list));
        }
    }
}
