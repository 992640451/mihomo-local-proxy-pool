using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // A requested reconnect lasts for this application run only. Never adopt an external mapping.
        readonly Dictionary<string,Pool> reconnects=new Dictionary<string,Pool>();
        void QueueLight(string id,int port)
        {
            Require(view.devices.Any(d=>d.id==id && d.port!=0 && d.state=="pending" && d.mode!="tun"),"当前没有待清理的轻量代理。");
            var pool=Pools().FirstOrDefault(p=>p.port==port && p.enabled && !p.stale && p.protocol!="SOCKS5" && p.strategy!=Rotation);
            Require(pool!=null,"请选择有效的轻量代理。");
            reconnects[id]=pool;
            view.message="将在原映射清理后接入 "+port;
        }
        void ScanAndReconnect()
        {
            view.devices=devices.Scan(false);
            foreach(var pair in reconnects.ToArray()){
                var d=view.devices.FirstOrDefault(item=>item.id==pair.Key);
                var previous=pair.Value;
                if(d!=null && d.state=="pending")continue;
                reconnects.Remove(pair.Key);
                var pool=Pools().FirstOrDefault(p=>p.port==previous.port);
                if(d==null || d.state!="available" || d.port!=0 || pool==null || pool.stale || !pool.enabled ||
                    pool.created!=previous.created || pool.protocol!=previous.protocol || pool.strategy!=previous.strategy ||
                    !pool.ids.SequenceEqual(previous.ids) || pool.optionsJson!=previous.optionsJson){
                    view.error="设备或代理池状态已变化，已取消自动接入。";continue;
                }
                try{devices.Connect(d.id,pool.port);view.message="已接入 "+pool.port;}
                finally{view.devices=devices.Scan(false);}
            }
        }
    }

    internal sealed partial class DesktopApp
    {
        bool genymotionTab;
        string selectedAndroid,selectedGenymotion;
        string selectedDevice
        {
            get {return genymotionTab?selectedGenymotion:selectedAndroid;}
            set {if(genymotionTab)selectedGenymotion=value;else selectedAndroid=value;}
        }
        void ShowDevices(bool genymotion)
        {
            if(busy || quitting || modal)return;
            genymotionTab=genymotion;
            Navigate(3);
        }
        async void DiagnoseConnection(Device device,bool lab)
        {
            string text=lab?"将按需安装 PPM Network Lab，并启动 6 轮自检。临时 VPN 仅覆盖该应用，期间请保持应用在前台并同意 VPN 授权。自检将通过代理执行 HTTPS 查询。继续？":
                "将从设备通过普通连接和代理通道分别用 HTTP 查询 ipwho.is。直连会向查询服务显示真实出口 IP。已安装 PPM Path Check 时还会通过 HTTPS 查询 ipinfo.io。继续？";
            if(!Confirm(text))return;
            var result=await Tool(new{action="pathDiagnostics",device.id,device.port,lab});
            if(result==null)return;
            var panel=Column();
            if(lab){
                panel.Children.Add(Title((bool)result["ok"]?"P1 自检通过":"P1 检查未全部通过"));
                panel.Children.Add(Detail("本地协议测试   "+result["passed"]+" / 6 轮     ·     诊断通道恢复   "+result["recovered"]+" / 2 次"));
                foreach(var key in new[]{"deviceCodes","hostCodes"}){
                    var line=Horizontal(Detail((key=="deviceCodes"?"模拟器":"电脑")+" HTTPS    "+result[key].Count()+" / 2"));
                    foreach(string code in result[key].Values<string>())line.Children.Add(Pad(Flag(code),6,0));
                    panel.Children.Add(line);
                }
                panel.Children.Add(Detail("耗时 "+((double)result["elapsed"]/1000).ToString("0.0")+" 秒。双栈 TCP、UDP 与 DNS 使用本地应答。"));
            }else{
                Action<string,string> country=(label,key)=>{
                    string code=(string)result[key];
                    panel.Children.Add(Pad(Row(Text(label),Flag(code),Text(String.IsNullOrEmpty(code)?"未确认":code)),0,10,true));
                };
                country("代理通道 · "+device.port,"proxied");country("普通连接 · Android shell","ordinary");
                panel.Children.Add(Detail((string)result["comparison"]=="different"?"普通连接与代理通道的公网 IP 不同。":
                    (string)result["comparison"]=="same"?"两条通道的公网 IP 相同，不能据此确认整机覆盖。":"未取得两条通道的有效结果。"));
                if(device.LocalEmulator){
                    country("独立应用 · 默认 HTTPS","https");country("独立应用 · 普通 TCP + TLS","socket");
                    panel.Children.Add(Detail("独立应用默认网络    "+((string)result["vpn"]=="yes"?"VPN":(string)result["vpn"]=="no"?"非 VPN":"未确认")));
                }
            }
            Form("网络诊断",panel,()=>"","关闭");
        }
        static StackPanel Field(string label,FrameworkElement input)
        {
            var caption=Text(label,13,"#49556B");caption.Margin=new Thickness(0,0,0,8);return Column(caption,input);
        }
        ComboBox AddressSelector(Pool[] pools,int selected,bool browser)
        {
            var addresses=new ComboBox{ItemTemplate=(DataTemplate)Resources["LabelTemplate"]};
            var byId=state.nodes.ToDictionary(n=>n.id);
            foreach(var p in pools){
                var nodes=p.ids.Where(byId.ContainsKey).Select(id=>byId[id]).ToArray();
                var active=nodes.FirstOrDefault(n=>n.id==p.activeId)??nodes.FirstOrDefault();
                bool mixed=String.IsNullOrEmpty(p.activeId) && nodes.Select(n=>n.code).Distinct().Count()>1;
                string region=mixed?"多地区":active==null?"":active.country;
                string name=String.IsNullOrEmpty(p.alias)?region+"代理":p.alias;
                string label=name+" · "+(browser?p.Address:p.port.ToString())+" · "+ShortName(active==null?p.name:active.name)+" · "+(browser?p.protocol:StrategyLabel(p));
                addresses.Items.Add(new MenuChoice{Name=label,Symbol=RegionImage(mixed || active==null?null:active.code)});
            }
            if(pools.Length==0)addresses.Items.Add(new MenuChoice{Name="选择代理池"});
            addresses.SelectedIndex=Math.Max(0,Array.FindIndex(pools,p=>p.port==selected));
            return addresses;
        }
        void AccessPage()
        {
            TabHeading("设备接入",
                TabButton("MuMu","DeviceMobile",page==3 && !genymotionTab,()=>ShowDevices(false)),
                TabButton("Genymotion","Devices",page==3 && genymotionTab,()=>ShowDevices(true)),
                TabButton("浏览器","Browser",page==4,()=>Navigate(4)));
            if(page==4){
                Browsers();
                var manualPools=state.pools.Where(p=>Ready(p) && p.strategy!="session-round-robin").ToArray();
                var manual=Column(Title("普通浏览器"),Detail("Chrome、Edge 等浏览器可手动接入。复制本机代理地址，填入代理扩展或系统代理设置。"));
                if(manualPools.Length==0)manual.Children.Add(Row(Detail("请先启用一个不使用会话轮换的代理。"),Btn("我的代理",()=>Navigate(1))));
                else{
                    var selection=AddressSelector(manualPools,0,true);
                    var copy=ActionButton("复制地址","Copy",()=>CopyUri(manualPools[selection.SelectedIndex],manualPools[selection.SelectedIndex].protocol=="SOCKS5"));
                    var arrow=ActionButton("","CaretDown",delegate{});
                    Drop(arrow,Option("HTTP",()=>CopyUri(manualPools[selection.SelectedIndex],false)),Option("SOCKS5",()=>CopyUri(manualPools[selection.SelectedIndex],true)));
                    Action update=()=>arrow.Visibility=manualPools[selection.SelectedIndex].protocol=="Mixed"?Visibility.Visible:Visibility.Collapsed;
                    selection.SelectionChanged+=delegate{update();};update();
                    manual.Children.Add(Field("代理地址",Row(selection,Horizontal(copy,arrow))));
                }
                body.Children.Add(Card(manual));return;
            }
            var devices=state.devices.Where(x=>x.Genymotion==genymotionTab).ToArray();
            var d=devices.FirstOrDefault(x=>x.id==selectedDevice)??devices.FirstOrDefault(x=>x.port!=0)??
                devices.FirstOrDefault(x=>x.state=="available")??devices.FirstOrDefault();
            selectedDevice=d==null?null:d.id;
            var select=new ComboBox{ItemsSource=devices.Length==0?new[]{"选择设备"}:
                devices.Select(x=>(x.name??"Android")+" · "+(x.state=="offline"?"离线":x.serial??"未连接")+(x.port==0?"":" · "+x.port)).ToArray(),
                SelectedIndex=d==null?0:Array.IndexOf(devices,d),IsEnabled=d!=null};
            select.SelectionChanged+=delegate{if(select.SelectedIndex>=0){selectedDevice=devices[select.SelectedIndex].id;Render();}};
            bool connected=d!=null && d.port!=0;
            bool cleaning=connected && d.state=="pending" && d.mode!="tun";
            bool tun=d!=null && (connected?d.mode=="tun":d.LocalEmulator && wholeDevice.Contains(d.id));
            var mode=new ComboBox{ItemsSource=new[]{"轻量 · 系统代理","整机 · TUN"},SelectedIndex=tun?1:0,IsEnabled=d!=null && d.LocalEmulator && !connected};
            mode.SelectionChanged+=delegate{if(mode.SelectedIndex==1)wholeDevice.Add(d.id);else wholeDevice.Remove(d.id);Render();};
            var available=state.pools.Where(p=>connected && !cleaning?p.port==d.port:
                Ready(p) && p.strategy!="session-round-robin" && (tun?p.protocol=="Mixed":p.protocol!="SOCKS5")).ToArray();
            int chosen=0;
            if(d!=null && !choices.TryGetValue(d.id,out chosen))chosen=d.nextPort;
            var pools=AddressSelector(available,chosen,false);
            pools.IsEnabled=(!connected || cleaning) && available.Length>0;
            pools.SelectionChanged+=delegate{if(d!=null && pools.SelectedIndex>=0)choices[d.id]=available[pools.SelectedIndex].port;};
            foreach(var box in new[]{select,mode,pools}){
                box.DropDownOpened+=delegate{choosingPool=true;};
                box.DropDownClosed+=delegate{choosingPool=false;};
            }
            var card=Column(Row(Column(Title(genymotionTab?"Genymotion 模拟器":"MuMu 模拟器"),Detail(genymotionTab?
                "选择本机 Genymotion Desktop 实例和代理池。支持 QEMU 多开。":"启动 MuMu 后选择设备和代理池。也可以通过 USB 连接已授权调试的 Android 设备。")),
                ActionButton("刷新设备","ArrowClockwise",async()=>await Send(new{action="scan"}))),
                HeadingRow(Columns("* 16 140 16 *",Field("设备",select),new Border(),Field("代理模式",mode),new Border(),Field("代理池",pools))));
            if(genymotionTab && d!=null){
                select.ToolTip=d.name;
                card.Children.Add(Detail(d.name+(String.IsNullOrEmpty(d.android)?"":"  ·  Android "+d.android)+
                    (d.verifiedGenymotion?"  ·  ADB "+d.serial:"")));
            }
            if(cleaning){
                var queue=Btn(d.nextPort==0?"清理后接入":"更换接入代理池",async()=>{
                    if(pools.SelectedIndex<0 || pools.SelectedIndex>=available.Length)return;
                    int port=available[pools.SelectedIndex].port;
                    if(Confirm("原代理清理完成后自动接入 "+port+"？退出本次桌面应用将取消排队。"))
                        await Send(new{action="queueLight",d.id,port});
                },true);
                queue.IsEnabled=available.Length>0;
                var cancel=Btn("取消接入",async()=>await Send(new{action="cancelLight",d.id}));
                cancel.Visibility=d.nextPort==0?Visibility.Collapsed:Visibility.Visible;
                card.Children.Add(HeadingRow(Horizontal(queue,Pad(cancel,10,0))));
                card.Children.Add(Detail(d.nextPort==0?"设备恢复连接后将先清理原代理。":"等待原代理清理，随后接入 "+d.nextPort+"。"));
            }else if(connected){
                card.Children.Add(Detail(DeviceStatus(d)));
                if(tun || d.state!="connected")DeviceActions(card,d,available);
                if(d.state=="connected" && !tun){
                    var test=Btn("验证代理出口",async()=>await Send(new{action="verifyLight",d.id,d.port}),true);
                    test.ToolTip="检查当前设备的系统代理和 ADB 映射，再通过对应本机端口查询出口。";
                    card.Children.Add(HeadingRow(Horizontal(test,Pad(Btn("断开并恢复原设置",async()=>await Send(new{action="disconnect",d.id})),10,0))));
                    if(available.Length!=0 && !String.IsNullOrEmpty(available[0].probe))card.Children.Add(Detail(available[0].probe));
                }
            }else{
                var connect=Btn("一键接入",async()=>{
                    if(d==null || pools.SelectedIndex<0 || pools.SelectedIndex>=available.Length)return;
                    var pool=available[pools.SelectedIndex];
                    string prompt=tun?"将 "+d.name+" 整机网络接入 "+pool.Address+"？\n按需安装或更新 PPM Network Lab 和 PPM Path Check。请在模拟器里允许 VPN 连接。":
                        "将 "+d.name+" 的系统 HTTP 代理接入 "+pool.Address+"？";
                    if(Confirm(prompt+"\n退出时会尝试恢复原设置。"))await Send(new{action="connect",d.id,pool.port,mode=tun?"tun":"light"});
                },true);
                connect.IsEnabled=d!=null && d.state=="available" && available.Length>0;
                card.Children.Add(HeadingRow(Horizontal(connect,Pad(Text("接入后自动维护连接",13,Slate),12,0))));
                if(d!=null && d.state!="available")card.Children.Add(Detail(DeviceStatus(d)));
                if(available.Length==0)card.Children.Add(HeadingRow(Btn(tun?"请启用 Mixed 代理池":"请启用 HTTP 或 Mixed 代理池",()=>Navigate(1))));
            }
            if(!String.IsNullOrEmpty(state.scanError) || devices.Length==0){
                string hint=genymotionTab?"未发现实例，请确认 Genymotion Desktop 已安装，且 gmtool 可列出本机设备。":"等待模拟器启动或真机连接，设备上线后会自动识别。";
                var error=Pad(Text(String.IsNullOrEmpty(state.scanError)?hint:state.scanError,13,String.IsNullOrEmpty(state.scanError)?Slate:"#B33438"),18,16);
                ((TextBlock)error.Child).TextWrapping=TextWrapping.Wrap;
                error.Background=Ink("#E9EBF1");error.CornerRadius=new CornerRadius(9);card.Children.Add(HeadingRow(error));
            }
            var help=Column(Text(tun?"整机模式 · Android VPN":"轻量模式 · HTTP / HTTPS 系统代理",13,"#49556B",true),
                Detail(tun?"需要在模拟器内授予 VPN 权限，并选择已启用的 Mixed 代理池。可在连接后验证 TCP、UDP 和 DNS 路径。":
                    "仅覆盖遵循 Android 系统代理的应用。部分游戏、原生网络库、UDP 和 DNS 可能绕过代理，断线后可能直连。"),
                Detail(tun?"电脑通道中断时，运行中的 VPN 会阻断联网。关闭 VPN 或重启期间可能直连。验证使用 PPM Path Check 访问外部 HTTPS、STUN 和 DNS 服务。":"出口验证会通过 HTTPS 查询 ipwho.is，仅用于诊断。"));
            var info=Icon("Info",16);info.VerticalAlignment=VerticalAlignment.Top;
            card.Children.Add(HeadingRow(Pad(Columns("28 *",info,help),0,16,true)));
            body.Children.Add(Surface(card,24,24));
            if(connected && !tun && d.state=="connected"){
                var actions=new List<FrameworkElement>{Btn("检测直连",()=>DiagnoseConnection(d,false))};
                if(d.LocalEmulator)actions.Add(ActionButton("运行 P1 自检","Pulse",()=>DiagnoseConnection(d,true)));
                body.Children.Add(Card(Column(Row(Column(Title("网络诊断"),Detail(d.name+" · 端口 "+d.port)),actions.ToArray()),
                    Detail("检测直连会用普通连接和代理通道分别通过 HTTP 查询 ipwho.is，仅显示地区和对照结果。"))));
            }
            var bindings=devices.Where(item=>item.port!=0).ToArray();
            if(bindings.Length>0){
                var rows=Column(Title("已配置设备"));
                foreach(var item in bindings)rows.Children.Add(HeadingRow(Row(Column(Text(item.name),Detail(DeviceStatus(item))),
                    Text(item.mode=="tun"?"整机 · TUN":"轻量 · 系统代理",13,Slate),Btn("查看",()=>{selectedDevice=item.id;Render();}),
                    Btn(item.nextPort!=0?"取消接入":item.state=="pending"?"重试清理":"断开并恢复",async()=>await Send(new{action=item.nextPort!=0?"cancelLight":"disconnect",item.id})))));
                body.Children.Add(Card(rows));
            }
        }
        void Preferences()
        {
            var header=Column(Text("系统设置",26,Navy,true),Detail("管理界面刷新、自动化 API、配置备份和系统诊断。"));
            header.Margin=new Thickness(0,0,0,12);body.Children.Add(header);
            string[] sections={"常规设置","自动化 API","备份与恢复","系统与诊断"};
            string[] descriptions={"界面行为","令牌与接口","配置迁移与恢复","版本、健康与环境"};
            string[] icons={"GearSix","ClipboardText","FileText","Pulse"};
            var links=Column();
            for(int i=0;i<sections.Length;i++){
                int index=i;
                var label=Column(Text(sections[i],14,i==settingTab?Orange:Navy,true),Text(descriptions[i],12,Slate));
                var button=Flat(Horizontal(Icon(icons[i],18,i==settingTab),Pad(label,9,0)),()=>{settingTab=index;Render();});
                button.HorizontalAlignment=HorizontalAlignment.Stretch;button.HorizontalContentAlignment=HorizontalAlignment.Left;
                button.Height=62;button.Padding=new Thickness(8,0,0,0);if(i==settingTab)button.Background=Ink("#FFF1E5");
                links.Children.Add(button);
            }
            var left=Surface(links,8,8);left.VerticalAlignment=VerticalAlignment.Top;
            var content=Column();var actions=Horizontal();
            var outer=body;var top=toolbar;
            body=content;toolbar=actions;
            try{
                if(settingTab==0)GeneralSettings();
                if(settingTab==1)Settings();
                if(settingTab==2)body.Children.Add(Card(Column(Title("备份与恢复"),Detail("备份用于迁移和灾难恢复，恢复会先显示完整变更预检。"),
                    Pad(Row(Column(Text("备份当前配置",14,Navy,true),Detail("加密导出订阅、节点凭据和端口池。")),Btn("加密导出",()=>ExportReport(false))),0,14,true),
                    Pad(Row(Column(Text("恢复配置",14,Navy,true),Detail("预检后替换当前订阅和端口配置。")),Btn("预检与恢复",RestoreReport)),0,14,true))));
                if(settingTab==3){
                    var uptime=DateTime.Now-System.Diagnostics.Process.GetCurrentProcess().StartTime;
                    body.Children.Add(Card(Column(Title("系统与诊断"),Detail("集中查看版本、核心状态和运行环境。"),
                        Columns("* * *",Column(Detail("应用版本"),Text(Find<TextBlock>("Version").Text)),
                            Column(Detail("Mihomo 核心"),Text(state.version??"不可用")),Column(Detail("服务运行"),Text((int)uptime.TotalHours+" 小时 "+uptime.Minutes+" 分钟"))))));
                    ReleaseControls();Diagnostics();
                }
            }finally{body=outer;toolbar=top;}
            if(actions.Children.Count>0)content.Children.Insert(0,Pad(actions,0,10));
            body.Children.Add(Columns(Narrow?"155 14 *":"218 20 *",left,new Border(),content));
        }
        void GeneralSettings()
        {
            var theme=new ComboBox{ItemsSource=new[]{"跟随系统","浅色","深色"},SelectedIndex=state.theme=="dark"?2:state.theme=="light"?1:0,Width=150};
            int[] values={0,30,60,300};
            var refresh=new ComboBox{ItemsSource=new[]{"关闭","30 秒","1 分钟","5 分钟"},SelectedIndex=Array.IndexOf(values,state.refreshSeconds),Width=150};
            var schedule=new CheckBox{Content="定时检测代理",IsChecked=state.scheduled,VerticalAlignment=VerticalAlignment.Center};
            var interval=new TextBox{Text=state.interval.ToString(),Width=105};
            body.Children.Add(Card(Column(Title("常规设置"),Detail("调整当前管理界面的显示和刷新方式。"),HeadingRow(Row(Text("外观主题"),theme)),
                HeadingRow(Row(Text("界面数据自动刷新"),refresh)),Detail("仅刷新界面数据，设备连接维护和定时检测独立运行。"),
                HeadingRow(Row(schedule,interval,Text("秒",13,Slate))),Detail("检测会产生网络流量。间隔为 300–86400 秒。"),
                HeadingRow(Btn("保存设置",async()=>{
                    int seconds;
                    if(!Int32.TryParse(interval.Text,out seconds) || seconds<300 || seconds>86400 || refresh.SelectedIndex<0){
                        Notice("请检查刷新和检测间隔。",true);return;
                    }
                    await Send(new{action="settings",theme=new[]{"system","light","dark"}[theme.SelectedIndex],
                        scheduled=schedule.IsChecked==true,interval=seconds,refreshSeconds=values[refresh.SelectedIndex]});
                },true)))));
            if(state.login)body.Children.Add(Card(Row(Title("已登录迁移账号"),Btn("取消记住登录",async()=>await Send(new{action="forget"})))));
        }
    }
}
