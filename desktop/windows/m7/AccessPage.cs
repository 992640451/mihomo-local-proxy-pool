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
        internal Action<VpnConsent> ConsentChanged=wait=>{};
        // A requested reconnect lasts for this application run only. Never adopt an external mapping.
        readonly Dictionary<string,Pool> reconnects=new Dictionary<string,Pool>();
        readonly Dictionary<string,string> deviceReports=new Dictionary<string,string>();
        void VerifyDevice(string id,int port,bool tun,bool automatic)
        {
            deviceReports.Remove(id);
            try{
                if(tun)view.message=devices.VerifyVpn(id);
                else{
                    Require(view.devices.Any(d=>d.id==id && d.state=="connected" && d.mode!="tun" && d.port==port),"设备代理或映射已变化，请重新连接。");
                    Probe(port);
                    view.message="已核对设备映射。本机代理出口 "+view.message;
                    deviceReports[id]=DateTime.Now.ToString("HH:mm:ss")+"  "+view.message;
                }
            }catch(Exception e){
                deviceReports[id]=(automatic?"代理已接入，出口尚未验证。":"出口尚未验证。")+Error(e);
                if(!automatic)throw;
                view.message=deviceReports[id];
            }finally{
                if(tun)view.devices=devices.Scan(false);
            }
        }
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
        readonly System.Windows.Threading.DispatcherTimer consentTimer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(250)};
        VpnConsent consent;
        void ShowConsent(VpnConsent wait)
        {
            consent=wait;
            consentTimer.Stop();
            Find<Border>("ConsentPanel").Visibility=wait==null?Visibility.Collapsed:Visibility.Visible;
            if(wait==null)return;
            if(quitting)wait.Cancel();
            Find<Button>("CancelConsent").IsEnabled=true;
            UpdateConsent();
            consentTimer.Start();
        }
        void UpdateConsent()
        {
            if(consent!=null)Find<TextBlock>("ConsentStatus").Text="请在模拟器中允许 VPN 连接，还剩 "+consent.Remaining+" 秒";
        }
        string selectedDevice;
        bool scanningDevices;
        async System.Threading.Tasks.Task RefreshDevices()
        {
            // A background scan must not disable input, steal focus or replace an
            // open picker. An explicit action always wins over an older snapshot.
            var previous=state;
            scanningDevices=true;
            try{
                var next=await session.CallAsync(new{action="scan"});
                if(previous!=state || busy || modal || quitting || choosingPool || page!=3)return;
                state=next;
                if(previous.scanError!=next.scanError || Files.Json(previous.devices)!=Files.Json(next.devices) ||
                    Files.Json(previous.pools)!=Files.Json(next.pools))Render();
                if(!String.IsNullOrEmpty(next.error))Notice(next.error,true);
            }catch(Exception ex){if(!quitting && !busy && previous==state)Fail(ex.Message);}
            finally{scanningDevices=false;}
        }
        sealed class DeviceChoice
        {
            public string Brand {get;private set;}
            public string Name {get;private set;}
            public string Details {get;private set;}
            public string Status {get;private set;}
            public Brush StatusInk {get;private set;}
            public Brush Accent {get;private set;}
            public Brush Tint {get;private set;}
            public string Description {get {return Brand+" · "+Name+" · "+Details+" · "+Status;}}
            public override string ToString(){return Description;}
            internal DeviceChoice(Device d)
            {
                Brand=d.Platform;
                Name=String.IsNullOrWhiteSpace(d.name)?Brand:d.name;
                Details=String.Join(" · ",new[]{d.blueInstance,String.IsNullOrEmpty(d.android)?null:"Android "+d.android,
                    d.serial==null || d.state=="offline"?null:"ADB "+d.serial,d.port==0?null:"代理 "+d.port}.Where(s=>s!=null));
                switch(d.state){
                    case "available": Status="可接入";break;
                    case "connected": Status="已接入";break;
                    case "pending": Status=d.nextPort==0?"等待清理":"已排队";break;
                    case "reconnecting": case "waiting": Status="等待连接";break;
                    case "offline": Status="离线";break;
                    case "unauthorized": Status="待授权";break;
                    case "adbDisabled": Status="ADB 未开启";break;
                    case "external": Status="外部代理";break;
                    case "vpnBusy": Status=d.vpnIssue=="ppm"?"PPM 未绑定":d.vpnIssue=="active"?"其他 VPN":"VPN 状态未知";break;
                    default: Status="需要处理";break;
                }
                StatusInk=Ink(d.state=="connected"?Green:d.state=="available"?(night?"#91BEFF":"#265EA6"):d.state=="offline"?Slate:Orange);
                Accent=Ink(Brand=="MuMu"?(night?"#91BEFF":"#2459A2"):Brand=="BlueStacks"?Green:
                    Brand=="Genymotion"?(night?"#D5ABFF":"#70429B"):Slate);
                Tint=Ink(Brand=="MuMu"?"#203877ED":Brand=="BlueStacks"?"#2010B981":Brand=="Genymotion"?"#209857DC":"#2078899A");
            }
        }
        static int DeviceOrder(Device d)
        {
            if(d.state=="connected")return 0;
            if(d.state=="available")return 1;
            return d.state=="offline" || d.state=="adbDisabled"?3:2;
        }
        static Border PlatformBadge(DeviceChoice item)
        {
            var label=Text(item.Brand,12,Slate,true);
            label.Foreground=item.Accent;label.HorizontalAlignment=HorizontalAlignment.Center;
            var badge=Pad(label,4,5);badge.Width=96;badge.Background=item.Tint;
            badge.CornerRadius=new CornerRadius(6);badge.VerticalAlignment=VerticalAlignment.Center;
            return badge;
        }
        string diagnosticKey;
        StackPanel diagnosticPanel;
        static string DiagnosticKey(Device d,int port){return d.id+":"+d.boot+":"+d.port+":"+port;}
        async void DiagnoseConnection(Device device,int port,bool lab)
        {
            string text=lab?"将按需安装 PPM Network Lab，并启动 6 轮自检。临时 VPN 仅覆盖该应用，期间请保持应用在前台并同意 VPN 授权。自检将通过代理执行 HTTPS 查询。继续？":
                "将从设备通过普通连接和代理通道分别用 HTTP 查询 ipwho.is。直连会向查询服务显示真实出口 IP。已安装 PPM Path Check 时还会通过 HTTPS 查询 ipinfo.io。继续？";
            if(device.port==0)text="将临时映射所选端口 "+port+"，检查结束后移除映射，不修改系统代理。\n"+text;
            if(!Confirm(text))return;
            diagnosticPanel=null;
            var operation=Tool(new{action="pathDiagnostics",device.id,port,lab});
            Notice(lab?"正在执行 6 轮自检，请在模拟器中允许 VPN 授权。":"正在对照普通连接和代理出口…");
            var result=await operation;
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
                country("代理通道 · "+port,"proxied");country("普通连接 · Android shell","ordinary");
                panel.Children.Add(Detail((string)result["comparison"]=="different"?"普通连接与代理通道的公网 IP 不同。":
                    (string)result["comparison"]=="same"?"两条通道的公网 IP 相同，不能据此确认整机覆盖。":"未取得两条通道的有效结果。"));
                if(device.CanTunnel){
                    country("独立应用 · 默认 HTTPS","https");country("独立应用 · 普通 TCP + TLS","socket");
                    panel.Children.Add(Detail("独立应用默认网络    "+((string)result["vpn"]=="yes"?"VPN":(string)result["vpn"]=="no"?"非 VPN":"未确认")));
                }
            }
            diagnosticKey=DiagnosticKey(device,port);
            diagnosticPanel=panel;Render();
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
                TabButton("模拟器","DeviceMobile",page==3,()=>Navigate(3)),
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
            var devices=state.devices.OrderBy(DeviceOrder).ThenBy(x=>x.Platform).ThenBy(x=>x.name).ThenBy(x=>x.id).ToArray();
            var d=devices.FirstOrDefault(x=>x.id==selectedDevice)??devices.FirstOrDefault();
            selectedDevice=d==null?null:d.id;
            var select=new ComboBox{IsEnabled=d!=null,MinHeight=58};
            if(d==null){select.Items.Add("选择设备");select.SelectedIndex=0;}
            else{
                select.ItemTemplate=(DataTemplate)Resources["DeviceTemplate"];
                select.ItemsSource=devices.Select(x=>new DeviceChoice(x)).ToArray();
                select.SelectedIndex=Array.IndexOf(devices,d);
                select.ToolTip=select.SelectedItem.ToString();
                select.SelectionChanged+=delegate{if(select.SelectedIndex>=0){selectedDevice=devices[select.SelectedIndex].id;Render();}};
            }
            bool connected=d!=null && d.port!=0;
            bool cleaning=connected && d.state=="pending" && d.mode!="tun";
            bool tun=d!=null && (connected?d.mode=="tun":d.CanTunnel && wholeDevice.Contains(d.id));
            bool canConnect=d!=null && d.state=="available";
            var mode=new ComboBox{ItemsSource=new[]{"轻量 · 系统代理","整机 · TUN"},SelectedIndex=tun?1:0,IsEnabled=canConnect && d.CanTunnel};
            mode.SelectionChanged+=delegate{if(mode.SelectedIndex==1)wholeDevice.Add(d.id);else wholeDevice.Remove(d.id);choices.Remove(d.id);Render();};
            var available=state.pools.Where(p=>(!connected || cleaning || p.port==d.port) &&
                Ready(p) && p.strategy!="session-round-robin" && (tun?p.protocol=="Mixed":p.protocol!="SOCKS5")).ToArray();
            int chosen=0;
            if(connected && !cleaning)chosen=d.port;
            else if(d!=null && !choices.TryGetValue(d.id,out chosen))chosen=d.nextPort;
            var pools=AddressSelector(available,chosen,false);
            if(chosen!=0 && !available.Any(p=>p.port==chosen)){
                if(available.Length==0)pools.Items.Clear();
                pools.Items.Add(new ComboBoxItem{Content=new MenuChoice{Name=chosen+"（不可用）"},ContentTemplate=pools.ItemTemplate,IsEnabled=false});
                pools.SelectedIndex=pools.Items.Count-1;
            }
            bool valid=pools.SelectedIndex>=0 && pools.SelectedIndex<available.Length;
            int selectedPort=valid?available[pools.SelectedIndex].port:0;
            pools.IsEnabled=(canConnect || cleaning) && available.Length>0;
            pools.SelectionChanged+=delegate{
                if(d!=null && pools.SelectedIndex>=0 && pools.SelectedIndex<available.Length){
                    choices[d.id]=available[pools.SelectedIndex].port;Render();
                }
            };
            System.Windows.Automation.AutomationProperties.SetName(select,"设备");
            System.Windows.Automation.AutomationProperties.SetName(mode,"代理模式");
            System.Windows.Automation.AutomationProperties.SetName(pools,"代理池");
            foreach(var box in new[]{select,mode,pools}){
                box.DropDownOpened+=delegate{choosingPool=true;};
                box.DropDownClosed+=delegate{choosingPool=false;};
            }
            int online=devices.Count(x=>x.boot!=null && x.state!="offline" && x.state!="ambiguous");
            var card=Column(Row(Horizontal(Title("模拟器接入"),Pad(Text(online+" 台在线 · "+devices.Count(x=>x.state=="connected")+" 台已接入",13,Slate),12,0)),
                ActionButton("刷新设备","ArrowClockwise",async()=>await Send(new{action="scan"}))),
                HeadingRow(Field("设备",select)),
                HeadingRow(Columns("2* 16 3*",Field("代理模式",mode),new Border(),Field("代理池",pools))));
            if(d!=null && (canConnect || d.state=="connected") && !d.CanTunnel)
                card.Children.Add(Detail(d.LocalEmulator?"整机 TUN 和 P1 自检需要 Android 10 或更高版本，此实例仅可使用轻量模式。":"通用 Android 设备仅支持轻量模式。"));
            if(!valid && chosen!=0)card.Children.Add(Detail("原代理池 "+chosen+" 不可用，请检查「我的代理」或重新选择。"));
            if(cleaning){
                var queue=Btn(d.nextPort==0?"清理后接入":"更换接入代理池",async()=>{
                    if(pools.SelectedIndex<0 || pools.SelectedIndex>=available.Length)return;
                    int port=available[pools.SelectedIndex].port;
                    if(Confirm("原代理清理完成后自动接入 "+port+"？退出本次桌面应用将取消排队。"))
                        await Send(new{action="queueLight",d.id,port});
                },true);
                queue.IsEnabled=valid && selectedPort!=d.nextPort;
                var cancel=Btn("取消接入",async()=>await Send(new{action="cancelLight",d.id}));
                cancel.Visibility=d.nextPort==0?Visibility.Collapsed:Visibility.Visible;
                card.Children.Add(HeadingRow(Horizontal(queue,Pad(cancel,10,0))));
                card.Children.Add(Detail(d.nextPort==0?"设备恢复连接后将先清理原代理。":"等待原代理清理，随后接入 "+d.nextPort+"。"));
            }else if(connected){
                card.Children.Add(Detail(DeviceStatus(d)+(d.state=="connected"?"。切换模式或代理池前，请先断开并恢复原设置。":"")));
                if(!String.IsNullOrEmpty(d.detail))card.Children.Add(Detail(d.detail));
                var test=Btn(tun?"验证整机出口":"验证代理出口",async()=>{
                    if(!tun || Confirm("将通过 PPM Path Check 访问外部 HTTPS、STUN 和 DNS 服务。继续？"))
                        await Send(new{action=tun?"verifyVpn":"verifyLight",d.id,d.port});
                },true);
                test.IsEnabled=d.state=="connected" && valid;
                card.Children.Add(HeadingRow(Horizontal(test,Pad(Btn("断开并恢复原设置",async()=>await Send(new{action="disconnect",d.id})),10,0))));
                if(d.state=="connected" && !String.IsNullOrEmpty(d.check))card.Children.Add(Detail(d.check));
            }else{
                var connect=Btn("一键接入",async()=>{
                    if(d==null || pools.SelectedIndex<0 || pools.SelectedIndex>=available.Length)return;
                    var pool=available[pools.SelectedIndex];
                    string target=d.Platform+" · "+d.name+"（"+d.serial+"）";
                    string prompt=tun?"将 "+target+" 整机网络接入 "+pool.Address+"？\n按需安装或更新 PPM Network Lab 和 PPM Path Check。请在模拟器里允许 VPN 连接。接入后自动验证 HTTPS、STUN 和 DNS。":
                        "将 "+target+" 的系统 HTTP 代理接入 "+pool.Address+"？\n接入后会核对 ADB 映射并通过本机端口查询 ipwho.is。";
                    if(!Confirm(prompt+"\n退出时会尝试恢复原设置。"))return;
                    var operation=Send(new{action="connect",d.id,pool.port,mode=tun?"tun":"light",verifyExit=true});
                    Notice(tun?"正在检查配套应用、建立整机通道并验证出口，请在模拟器中允许 VPN 授权。":"正在接入并验证代理出口…");
                    await operation;
                },true);
                connect.IsEnabled=canConnect && valid;
                card.Children.Add(HeadingRow(Horizontal(connect,Pad(Text("接入后自动维护连接",13,Slate),12,0))));
                if(d!=null && d.state!="available")card.Children.Add(Detail(DeviceStatus(d)));
                if(d!=null && d.state=="vpnBusy" && d.vpnIssue=="ppm"){
                    card.Children.Add(HeadingRow(Btn("打开模拟器 VPN 设置",async()=>{
                        await Send(new{action="vpnSettings",d.id});
                    })));
                    card.Children.Add(Detail("断开后设备可能直连。确认状态变为可接入后，选择整机模式重新接入。"));
                }
                if(available.Length==0)card.Children.Add(HeadingRow(Btn(tun?"请启用 Mixed 代理池":"请启用 HTTP 或 Mixed 代理池",()=>Navigate(1))));
            }
            if(!String.IsNullOrEmpty(state.scanError) || devices.Length==0){
                string hint="启动 MuMu、Genymotion、BlueStacks，或通过 USB 连接已授权调试的 Android 设备。";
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
            if(d==null || diagnosticKey!=DiagnosticKey(d,selectedPort))diagnosticPanel=null;
            if(d!=null && valid && !tun && (canConnect || d.state=="connected")){
                var actions=new List<FrameworkElement>{Btn("检测直连",()=>DiagnoseConnection(d,selectedPort,false))};
                if(d.CanTunnel)actions.Add(ActionButton("运行 P1 自检","Pulse",()=>DiagnoseConnection(d,selectedPort,true)));
                var diagnostics=Column(Row(Column(Title("网络诊断"),Detail(d.name+" · 端口 "+selectedPort)),actions.ToArray()));
                if(diagnosticPanel!=null){
                    var owner=diagnosticPanel.Parent as Panel;
                    if(owner!=null)owner.Children.Remove(diagnosticPanel);
                    diagnostics.Children.Add(diagnosticPanel);
                }
                diagnostics.Children.Add(Detail("检测直连会用普通连接和代理通道分别通过 HTTP 查询 ipwho.is，仅显示地区和对照结果。"));
                body.Children.Add(Card(diagnostics));
            }
            var bindings=devices.Where(item=>item.port!=0).ToArray();
            if(bindings.Length>0){
                var rows=Column(Title("已配置设备"));
                foreach(var item in bindings){
                    var choice=new DeviceChoice(item);
                    var title=Text(choice.Name,14,Navy,true);title.ToolTip=choice.Description;title.TextWrapping=TextWrapping.Wrap;
                    var summary=(item.mode=="tun"?"整机 · TUN":"轻量 · 系统代理")+" · "+item.port+(item.nextPort==0?"":" → "+item.nextPort)+" · "+choice.Status;
                    rows.Children.Add(HeadingRow(Row(Columns("96 12 *",PlatformBadge(choice),new Border(),Column(title,Detail(summary))),
                        Btn("查看",()=>{selectedDevice=item.id;Render();Find<ScrollViewer>("Scroll").ScrollToTop();}),
                        Btn(item.nextPort!=0?"取消接入":item.state=="pending"?"重试清理":"断开并恢复",async()=>await Send(new{action=item.nextPort!=0?"cancelLight":"disconnect",item.id})))));
                }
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
