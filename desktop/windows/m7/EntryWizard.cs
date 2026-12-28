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

        // Poll only local readiness. Capture still rechecks ownership and the selected
        // node on every round, even if the user switches clients after this dialog.
        bool WaitForClient(int port,string name,Func<Task<JObject>> check)
        {
            var dialog=new Window{Title="采集官方入口",Owner=MainWindow,Width=540,
                WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
                SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize};
            var status=Detail("正在检查自由猫连接…");
            status.MinHeight=44;
            var next=Btn("开始采集",()=>dialog.DialogResult=true,true);
            Action<bool> setReady=ready=>{
                next.IsEnabled=ready;
                next.Opacity=ready?1:0.5;
                next.Content=ready?"开始采集":"等待连接";
            };
            setReady(false);
            var cancel=Btn("取消",()=>dialog.DialogResult=false);
            cancel.IsCancel=true;
            var content=Column(Title("连接自由猫 · "+port),Detail("请在自由猫中选择以下节点，并打开连接开关。"),
                Title(name),status,Detail("采集通常需要 2 次 HTTPS 请求，最多 "+Session.MaxCaptureAttempts+" 次，网络较慢时约需 35 秒。请保持节点和代理模式不变。"),
                Row(cancel,next));
            dialog.Content=new Border{Padding=new Thickness(24),Child=content};
            ApplyTheme(dialog);
            dialog.Loaded+=async delegate{
                while(dialog.IsVisible)
                {
                    try
                    {
                        var ready=await check();
                        if(!dialog.IsVisible)return;
                        status.Text="已连接 · 已核对订阅、节点和官方混合端口 "+ready["listener"];
                        setReady(true);
                    }
                    catch(Exception error)
                    {
                        if(!dialog.IsVisible)return;
                        setReady(false);
                        status.Text=error is UserError?error.Message:"暂时无法读取自由猫状态，正在重试…";
                    }
                    await Task.Delay(800);
                }
            };
            modal=true;
            try {return dialog.ShowDialog()==true;}
            finally {modal=false;}
        }

        async void EntryWizard(Pool pool)
        {
            int port=pool.port;
            if(await CheckPortPin(port) || quitting)return;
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
            var readiness=JObject.FromObject(new {action="entryReady",port,id});
            JObject capture;
            do
            {
                if(record==null && !WaitForClient(port,name,()=>session.ToolAsync(readiness)))return;
                capture=await EntryStep(new {action="entryCapture",port,id,record},
                    record==null?"正在采集入口，超时会自动重试，请保持自由猫连接…":"正在核对已验证的入口…");
            }while(record==null && capture==null && !quitting);
            if(capture==null)return;
            string ticket=(string)capture["ticket"];
            var summary=name+"    "+target["address"]+"  →  "+capture["address"];
            JObject inspect;
            do
            {
                if(!Form("检查入口证书",Column(Detail(summary),
                    Detail((bool)capture["same"]?"采集地址与当前入口相同，可继续检查证书或取消后重新采集。":"候选入口已就绪。"),
                    Detail("请断开电脑上的自由猫和其他 VPN，恢复日常网络。模拟器内的 PPM VPN 可保持连接。此步只检查 TCP 和 TLS，不发送节点凭据。")),
                    ()=>"","检查入口"))return;
                inspect=await EntryStep(new {action="entryInspect",port,id,ticket},"正在检查路由、TCP 与 TLS…");
                if(quitting)return;
            }while(inspect==null);
            var pin=(string)inspect["pin"];
            bool needsApproval=pin!=null && !(bool)inspect["trusted"] && !(bool)inspect["smart"];
            string warning=(bool)inspect["pinChanged"]?"入口地址未变，但证书指纹与上次保存的不一致。\n":"";
            if(needsApproval && !Confirm(warning+"入口证书未通过系统信任校验，无法排除冒用风险。\n\n"+summary+
                "\n证书指纹 SHA-256\n"+pin+"\n公钥 SPKI SHA-256\n"+inspect["spki"]+
                "\n\n请核对来源和指纹。验证应用后，同一入口再次使用该证书或公钥时将自动复测并更新。\n\n是否信任并继续？"))return;
            JObject verified;
            do
            {
                verified=await EntryStep(new {action="entryVerify",port,id,ticket,confirmPin=needsApproval},
                    "正在用独立内核核对两次 HTTPS 出口…");
                if(quitting)return;
                if(verified==null && !Confirm("入口已采集，出口验证未通过，原配置未改动。\n\n"+
                    "是否使用本次采集的地址和相同的证书校验设置重试出口验证？\n请保持自由猫断开。若已过期或证书变化，请取消并重新采集。"))return;
            }while(verified==null);
            string protocols=pool.protocol=="Mixed"?"HTTP 和 SOCKS5":pool.protocol;
            if(!Form("应用入口 · "+port,Column(Detail(summary),
                Detail(protocols+" 验证通过，两次出口地区一致    "+verified["country"]),
                Detail(pin==null?"证书已通过系统验证。":"本次连接已限定为已核对的证书指纹。"),
                Detail("共用此节点的端口    "+String.Join("、",capture["affected"].Values<int>())),
                Detail("设备绑定将保留，无需断开模拟器。重载内核配置时，现有连接可能短暂中断。"),
                Detail("请先结束活动代理会话并关闭已接入的浏览器。正式节点或端口复测失败时将自动回滚。")),
                ()=>"","应用新入口"))return;
            var applied=await EntryStep(new {action="entryApply",port,id,ticket},"正在重载、复测节点和正式端口…");
            if(quitting)return;
            await Send(new {action="snapshot"},true);
            Render();
            if(applied!=null)Notice(port+" 已通过复测，已保存 "+name+" 的入口。"+(pool.ids.Length>1?"其他节点请分别验证。":""));
        }
    }
}
