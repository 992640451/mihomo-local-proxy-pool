using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using System.Windows.Media.Imaging;
using System.Windows.Markup;
using System.IO;
using System.Reflection;

namespace ProxyPortManager
{
    // Alternate entry point, never included in a package. No Session, tray, polling or real profile.
    internal sealed partial class Android
    {
        // Replay protocol messages in memory without a device, a socket or a live proxy.
        internal static void ReviewLab()
        {
            var lab=new LabSession();
            Func<string,string> reply=line=>lab.Reply(lab.key+" "+line,()=>"JP");
            if(reply("0 START")!="-" || reply("1 S11111-22-0")!=null)throw new InvalidDataException("Start");
            for(int i=1;i<=6;i++){
                foreach(string type in new[]{"T4","T6","U4","U6","DNS"}){
                    if(type=="U4" && (i==2 || i==4) && reply(i+" U4")!=null)throw new InvalidDataException("Drop");
                    if(reply(i+" "+type)==null)throw new InvalidDataException(type);
                }
                if(i==1 || i==6)reply(i+" HJP-160");
                if(reply(i+" S11111-200-0")!="-")throw new InvalidDataException("Round");
            }
            if(reply("6 DONE")!="-" || !(bool)JObject.FromObject(lab.Report())["ok"])throw new InvalidDataException("Results");
            Console.WriteLine("P1 in-memory replay passed");
        }
    }
    internal static class ReviewRunner
    {
        [STAThread]
        static int Main()
        {
            Environment.SetEnvironmentVariable("PPM_SETUP_TEST_ID",Guid.NewGuid().ToString("N"));
            try {Android.ReviewLab();DesktopApp.Review();return 0;}catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        }
    }
    internal sealed partial class DesktopApp
    {
        internal static void Review()
        {
            var app=new DesktopApp(Guid.NewGuid().ToString("N"));
            app.DrawPages();
        }
        void DrawPages()
        {
            using(var layout=Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
                MainWindow=(Window)XamlReader.Load(layout);
            Resources=MainWindow.Resources;
            body=Find<StackPanel>("Body");toolbar=Find<StackPanel>("Toolbar");nav=Find<StackPanel>("Nav");
            MainWindow.WindowStartupLocation=WindowStartupLocation.Manual;MainWindow.Left=-15000;MainWindow.Top=-15000;
            MainWindow.ShowInTaskbar=MainWindow.ShowActivated=false;
            MainWindow.Width=1385;MainWindow.Height=836;
            MainWindow.Show();
            Working(false);Find<Border>("Toast").Visibility=Visibility.Collapsed;
            string[] names={"日本","美国","新加坡","中国香港"},codes={"JP","US","SG","HK"};
            var nodes=Enumerable.Range(0,4).Select(i=>new Node{id=i.ToString(),code=codes[i],country=names[i],
                name=names[i]+" Y0"+(i+1)+" | IEPL",type="VLESS",provider="示例订阅",providerId="demo"}).ToArray();
            state=new Snapshot{theme="light",interval=600,refreshSeconds=30,devices=new Device[0],entries=new Source[0],
                tokens=new Token[0],checks=new Check[0],nodes=nodes,
                subscriptions=new[]{new Subscription{id="demo",name="示例订阅",enabled=true,remote=true,count=4,masked="https://example.org/••••",updated=Files.Now,intervalSeconds=3600}},
                pools=nodes.Select((n,i)=>new Pool{port=29600+i,ids=new[]{n.id},name=n.name,enabled=true,protocol="Mixed",strategy="select"}).ToArray()};
            health=JObject.FromObject(new {stats=new int[0],latest=new int[0],running=false,totals=new{attempts=0,successes=0},status="暂无检测任务",trend=new int[0],hour=Files.Now/3600000});
            auditData=JObject.FromObject(new {logUnavailable=false,more=false,rows=new int[0]});
            foreach(int width in new[]{1385,960}){
                MainWindow.Width=width;MainWindow.UpdateLayout();
                foreach(int index in new[]{0,1,2,10,3,4,5,6,8,9}){
                    advanced=index==8 || index==9;filtering=index==1;
                    page=index;
                    for(settingTab=0;settingTab<(page==6?4:1);settingTab++)Draw(width+"-"+index+"-"+settingTab);
                }
            }
            page=1;poolRegion="JP";filtering=true;Draw("filtered");poolRegion="";
            state.devices=new[]{new Device{id="sample",serial="127.0.0.1:16384",name="MuMu 12",android="12",boot="m",mumu=true,port=29600,state="connected"}};
            page=3;advanced=false;Draw("connected");
            state.devices[0].mode="tun";Draw("vpn");
            state.devices[0].mode="light";state.devices[0].state="pending";state.devices[0].nextPort=29601;Draw("pending");
            var geny=new Device{id="genymotion:test",serial="127.0.0.1:6555",name="Roleta-BR-Galaxy-A14-API35",
                android="15",boot="g",verifiedGenymotion=true,state="available"};
            var pie=new Device{id="pie",serial="127.0.0.1:5555",name="BlueStacks App Player",blueInstance="Pie64",
                verifiedBlueStacks=true,android="9",boot="b",state="available"};
            state.devices=new[]{state.devices[0],geny,new Device{id="genymotion:offline",name="Pixel 6",state="offline"},pie,
                new Device{id="mobile",name="USB 调试设备",serial="usb",android="14",boot="u",state="available"}};
            selectedDevice=geny.id;
            Draw("genymotion");
            var picker=Controls(body).OfType<ComboBox>().First();
            var options=picker.Items.Cast<DeviceChoice>().ToArray();
            if(selectedDevice!=geny.id || options.Length!=5 || options.Select(x=>x.Brand).Distinct().Count()!=4 ||
                options.Last().Status!="离线")throw new InvalidDataException("Unified device picker");
            wholeDevice.Add(geny.id);
            Draw("genymotion-tun");
            geny.mode="tun";geny.port=29603;geny.state="connected";geny.check="HTTPS BR · TCP BR";
            Draw("genymotion-connected");
            picker=Controls(body).OfType<ComboBox>().First();
            if(selectedDevice!=geny.id || ((DeviceChoice)picker.Items[0]).Brand!="Genymotion")throw new InvalidDataException("Device order");
            picker.SelectedIndex=picker.Items.Cast<DeviceChoice>().ToList().FindIndex(x=>x.Brand=="BlueStacks");
            Draw("bluestacks");
            var selectors=Controls(body).OfType<ComboBox>().ToArray();
            if(selectedDevice!=pie.id || selectors[1].IsEnabled || !selectors[2].IsEnabled)throw new InvalidDataException("Pie64 light only");
            selectors[2].SelectedIndex=3;
            state.devices=state.devices.Reverse().ToArray();
            Draw("unified");
            if(selectedDevice!=pie.id || Controls(body).OfType<ComboBox>().ElementAt(2).SelectedIndex!=3)throw new InvalidDataException("Refresh selection");
            state.pools[3].stale=true;Draw("unified-unavailable");
            if(Controls(body).OfType<Button>().Single(b=>b.Content as string=="一键接入").IsEnabled)
                throw new InvalidDataException("Unexpected pool fallback");
            state.pools[3].stale=false;
            pie.state="connected";pie.port=29603;
            MainWindow.Width=1385;Draw("unified-connected");
            state.theme="dark";Draw("unified-dark");state.theme="light";
            page=0;advanced=false;
            MainWindow.Width=1385;MainWindow.UpdateLayout();
            EventManager.RegisterClassHandler(typeof(Window),Window.LoadedEvent,new RoutedEventHandler((sender,args)=>{
                var window=(Window)sender;
                if(window==MainWindow || drawerDrawn)return;
                window.UpdateLayout();
                Capture(window,"drawer");drawerDrawn=true;
                window.DialogResult=false;
            }));
            EditPool(null);
            ReviewCapture();
            state.pools[1].probeState="online";state.pools[1].probeCode="US";state.pools[1].probeDetail="182 ms";
            state.theme="dark";page=0;MainWindow.Width=1385;MainWindow.UpdateLayout();Draw("dark");
            ReviewUpdates("dark");
            state.theme="light";state.nodes=new Node[0];state.pools=new Pool[0];state.subscriptions=new Subscription[0];Draw("welcome");
            ReviewUpdates("light");
            if(!drawerDrawn)throw new InvalidDataException("Drawer did not render.");
            MainWindow.Close();
        }
        bool drawerDrawn;
        void ReviewCapture()
        {
            int step=0;
            var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
            int attempts=0;
            timer.Tick+=delegate{
                var dialog=Windows.OfType<Window>().FirstOrDefault(w=>w.Title=="采集官方入口");
                if(dialog==null)return;
                if(++attempts>60){dialog.Close();return;}
                var controls=Controls(dialog).ToArray();
                var start=controls.OfType<Button>().Single(b=>!b.IsCancel);
                bool ready=step==1;
                string message=ready?"已连接":"等待自由猫连接";
                if(start.IsEnabled!=ready || (string)start.Content!=(ready?"开始采集":"等待连接") ||
                    !controls.OfType<TextBlock>().Any(t=>t.Text.StartsWith(message)))return;
                dialog.UpdateLayout();
                Capture(dialog,"capture-"+step);
                if(++step==3)dialog.Close();
            };
            timer.Start();
            try
            {
                bool accepted=WaitForClient(29688,"测试节点",()=>{
                    if(step!=1)throw new UserError("等待自由猫连接。本机混合端口 7892 尚未开始监听。");
                    return System.Threading.Tasks.Task.FromResult(JObject.FromObject(new {listener=7892}));
                });
                if(accepted || step!=3)throw new InvalidDataException("Capture readiness dialog failed.");
            }
            finally {timer.Stop();}
        }
        void ReviewUpdates(string theme)
        {
            currentRelease="1.7.0";
            latest=new DesktopUpdate("1.7.1","- 支持在线检查、后台下载和重启安装。\n- 保留本地更新包和版本回退。","fixture");
            lastChecked=DateTime.Now;
            autoDownload=true;
            var view=BuildUpdatePanel();
            var host=new Window{Content=view,SizeToContent=SizeToContent.WidthAndHeight,WindowStyle=WindowStyle.None,
                ResizeMode=ResizeMode.NoResize,ShowActivated=false,ShowInTaskbar=false,
                WindowStartupLocation=WindowStartupLocation.Manual,Left=-15000,Top=-15000};
            host.Show();
            try {
                Controls(view).OfType<Expander>().Single().IsExpanded=true;
                foreach(var step in new[]{"下载更新","下载中  52%","立即更新并重启"}){
                    downloading=step.StartsWith("下载中");
                    downloadPercent=52;
                    readyFile=step=="立即更新并重启"?"fixture.ppm":null;
                    UpdateStatus();
                    host.UpdateLayout();
                    if(!Controls(view).OfType<Button>().Any(button=>button.Content as string==step))
                        throw new InvalidDataException(step);
                    Capture(host,"update-"+theme+(downloading?"-progress":readyFile==null?"-found":"-ready"));
                }
            } finally {
                host.Close();
                latest=null;readyFile=null;refreshPanel=null;
            }
        }
        void Draw(string name)
        {
            Render();MainWindow.UpdateLayout();
            Capture(MainWindow,name);
        }
        void Capture(Window window,string name)
        {
            var rootPanel=(FrameworkElement)window.Content;
            var image=new RenderTargetBitmap((int)rootPanel.ActualWidth,(int)rootPanel.ActualHeight,96,96,PixelFormats.Pbgra32);
            image.Render(rootPanel);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using(var file=File.Create(Path.Combine(root,name+".png")))encoder.Save(file);
            Console.WriteLine(name+" "+image.PixelWidth+"x"+image.PixelHeight);
        }
    }
}
