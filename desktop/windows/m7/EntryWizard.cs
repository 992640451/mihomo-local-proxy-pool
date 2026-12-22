using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        async Task<JObject> EntryStep(object input,string progress)
        {
            if(busy || quitting || session==null)return null;
            Working(true,true);
            Notice(progress);
            try
            {
                var result=await session.ToolAsync(JObject.FromObject(input));
                return quitting?null:result;
            }
            catch(Exception ex)
            {
                string message=ex is UserError?ex.Message:"操作未完成，请检查客户端、网络及本地数据。";
                if(!quitting)
                {
                    modal=true;
                    try {MessageBox.Show(MainWindow,message,"入口修复",MessageBoxButton.OK,MessageBoxImage.Warning);}
                    finally {modal=false;}
                }
                return null;
            }
            finally {Working(false);if(quitting)Finish();}
        }

        async void EntryWizard(Pool pool)
        {
            int port=pool.port;
            var plan=await EntryStep(new {action="entryPlan",port},"正在核对端口与可用入口…");
            if(plan==null)return;
            var options=plan["options"].ToArray();
            var nodes=new ComboBox{ItemsSource=options.Select(n=>n["name"]+"    ·    "+n["address"]+"    "+n["status"]+
                ((bool)n["confirmed"]?"    已应用修复":"")).ToArray()};
            var source=new ComboBox();
            Action update=()=>{
                var node=options[nodes.SelectedIndex];
                var previous=node["saved"].Select(r=>"已验证候选    "+r["address"]+"    "+r["country"]);
                source.ItemsSource=previous.Concat(new[]{"从自由猫客户端采集新入口"}).ToArray();
                source.SelectedIndex=0;
            };
            nodes.SelectionChanged+=delegate{update();};
            nodes.SelectedIndex=0;
            if(!Form("修复入口 · "+port,Column(Detail("选择要修复的节点。主备节点分别验证，原有顺序保持不变。"),
                nodes,Detail("入口来源"),source,Detail("新入口只在本次向导中暂存 10 分钟。最后确认前不会切换线路。")),
                ()=>"","下一步"))return;
            var target=options[nodes.SelectedIndex];
            string id=(string)target["id"],name=(string)target["name"];
            var saved=target["saved"].ToArray();
            var record=source.SelectedIndex<saved.Length?(string)saved[source.SelectedIndex]["record"]:null;
            if(record==null && !Form("采集官方入口",Column(Title(name),
                Detail("在自由猫中选择上方同名节点，连接后保持客户端打开。"),
                Detail("请暂停其他代理流量。管理器会通过官方端口发起 2–3 次 HTTPS 请求，核对账号、进程和新连接。")),
                ()=>"","开始采集"))return;
            var capture=await EntryStep(new {action="entryCapture",port,id,record},"正在确认节点归属与入口地址…");
            if(capture==null)return;
            string ticket=(string)capture["ticket"];
            var summary=name+"    "+target["address"]+"  →  "+capture["address"];
            JObject inspect;
            do
            {
                if(!Form("检查入口证书",Column(Detail(summary),
                    Detail((bool)capture["same"]?"采集地址与当前入口相同，可继续检查证书或取消后重新采集。":"候选入口已就绪。"),
                    Detail("请断开自由猫和其他 VPN，恢复日常网络后继续。此步只检查 TCP 和 TLS，不发送节点凭据。")),
                    ()=>"","检查入口"))return;
                inspect=await EntryStep(new {action="entryInspect",port,id,ticket},"正在检查路由、TCP 与 TLS…");
                if(quitting)return;
            }while(inspect==null);
            var pin=(string)inspect["pin"];
            if(pin!=null && !Confirm("入口证书未通过系统信任校验，无法排除冒用风险。\n\n"+summary+
                "\n证书指纹 SHA-256\n"+pin+"\n\n该订阅允许兼容连接。请核对来源和指纹，确认后仅使用此证书验证当前节点。证书变化将停止连接。\n\n是否信任此指纹并继续？"))return;
            var verified=await EntryStep(new {action="entryVerify",port,id,ticket,confirmPin=pin!=null},
                "正在用独立内核核对两次 HTTPS 出口…");
            if(verified==null)return;
            string protocols=pool.protocol=="Mixed"?"HTTP 和 SOCKS5":pool.protocol;
            if(!Form("应用入口 · "+port,Column(Detail(summary),
                Detail(protocols+" 验证通过，两次出口地区一致    "+verified["country"]),
                Detail(pin==null?"证书已通过系统验证。":"仅信任刚才确认的证书指纹。"),
                Detail("共用此节点的端口    "+String.Join("、",capture["affected"].Values<int>())),
                Detail("应用会重载整个内核配置，可能短暂影响其他连接。正式节点或端口复测失败时将自动回滚。")),
                ()=>"","应用新入口"))return;
            var applied=await EntryStep(new {action="entryApply",port,id,ticket},"正在重载、复测节点和正式端口…");
            if(quitting)return;
            await Send(new {action="snapshot"},true);
            Render();
            if(applied!=null)Notice(port+" 已通过复测，已保存 "+name+" 的入口。"+(pool.ids.Length>1?"其他节点请分别验证。":""));
        }
    }
}
