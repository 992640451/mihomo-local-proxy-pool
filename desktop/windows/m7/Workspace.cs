using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Newtonsoft.Json.Linq;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ProxyPortManager
{
    internal partial class Snapshot { public int refreshSeconds,poolOrder; }
    internal sealed partial class Session
    {
        static string DisplaySource(string source)
        {
            Uri uri;
            return Uri.TryCreate(source,UriKind.Absolute,out uri) && (uri.Scheme=="http" || uri.Scheme=="https")
                ? uri.Scheme+"://"+uri.Host+"/••••" : "本地配置";
        }
    }

    internal sealed partial class DesktopApp
    {
        static bool night;
        bool advanced;
        int settingTab;
        long lastRefresh;
        readonly DispatcherTimer toastTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(4)};
        static readonly Dictionary<string,string> darkColors=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase){
            {"#F6F7FA","#101319"},{"#FFFFFF","#191D25"},{Navy,"#F1F4FA"},{"#49556B","#C5CEDE"},
            {"#DCE1E9","#39414E"},{"#E9EBF1","#2C323E"},{"#F7F8FB","#20252E"},{"#EEF1F6","#282F39"},
            {Slate,"#A3AEC0"},{Orange,"#FFAE6C"},{"#FFF1E5","#3A2B23"},{Green,"#55DBA8"},
            {"#B33438","#FF8E93"},{"#B73925","#FFA18E"},{"#506781","#BECFE1"}};
        static Brush Palette(string color)
        {
            string mapped;
            if(night && darkColors.TryGetValue(color,out mapped))color=mapped;
            return (Brush)new BrushConverter().ConvertFromString(color);
        }
        void ThemeWindow(Window window)
        {
            window.Background=Ink("#F6F7FA");window.Foreground=Ink(Navy);
            window.FontFamily=MainWindow.FontFamily;
        }
        void UpdatePalette()
        {
            bool systemDark=false;
            if(state.theme=="system")try{
                systemDark=Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1))==0;
            }catch(System.Security.SecurityException){}
            night=state.theme=="dark" || systemDark;
            string[] keys={"Canvas","Panel","Ink","Sub","Line","Soft","Hover","Tint"};
            string[] colors={"#F6F7FA","#FFFFFF",Navy,"#49556B","#DCE1E9","#E9EBF1","#F7F8FB","#FFF1E5"};
            for(int i=0;i<keys.Length;i++)Resources[keys[i]]=Ink(colors[i]);
        }
        static readonly Lazy<JObject> images=new Lazy<JObject>(()=>Files.Parse(Files.Resource("wpf.json")));
        static readonly Dictionary<string,BitmapImage> cache=new Dictionary<string,BitmapImage>();
        static BitmapImage Bitmap(string key)
        {
            BitmapImage image;
            if(!cache.TryGetValue(key,out image)){
                image=new BitmapImage();
                using(var stream=new System.IO.MemoryStream(Convert.FromBase64String((string)images.Value[key]))){
                    image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;image.StreamSource=stream;image.EndInit();
                }
                image.Freeze();cache.Add(key,image);
            }
            return image;
        }
        static Image Icon(string name,double size=18,bool active=false,string variant=null)
        {
            string suffix=variant ?? (active?(night?"night":"active"):(night?"dark":"light"));
            return new Image{Width=size,Height=size,Source=Bitmap(name+suffix)};
        }
        static FrameworkElement Flag(string code,double size=19)
        {
            if(String.IsNullOrEmpty(code) || images.Value[code]==null)return Icon("GlobeHemisphereEast",size);
            return new Border{Width=size,Height=size,CornerRadius=new CornerRadius(size/2),
                Background=new ImageBrush(Bitmap(code)),BorderBrush=Ink("#24192235"),BorderThickness=new Thickness(1),
                VerticalAlignment=VerticalAlignment.Center};
        }
        static Border Surface(UIElement child,double x=24,double y=20)
        {
            return new Border{Child=child,CornerRadius=new CornerRadius(16),Background=Ink("#FFFFFF"),
                BorderThickness=new Thickness(1),BorderBrush=Ink("#E9EBF1"),Padding=new Thickness(x,y,x,y),Margin=new Thickness(0,0,0,20)};
        }
        static Border Pad(UIElement child,double x,double y,bool rule=false)
        {
            return new Border{Child=child,Padding=new Thickness(x,y,x,y),BorderBrush=Ink("#E9EBF1"),
                BorderThickness=new Thickness(0,rule?1:0,0,0)};
        }
        static StackPanel Horizontal(params UIElement[] children)
        {
            var panel=Column(children);panel.Orientation=Orientation.Horizontal;return panel;
        }
        static Grid Columns(string widths,params FrameworkElement[] items)
        {
            var grid=new Grid();
            var converter=new GridLengthConverter();
            foreach(var token in widths.Split(' '))grid.ColumnDefinitions.Add(new ColumnDefinition{
                Width=(GridLength)converter.ConvertFromInvariantString(token)});
            for(int i=0;i<items.Length;i++){Grid.SetColumn(items[i],i);grid.Children.Add(items[i]);}
            return grid;
        }
        static Button Flat(UIElement child,Action click)
        {
            var b=Btn("",click);b.Content=child;b.Padding=new Thickness(0);b.MinHeight=0;
            b.BorderThickness=new Thickness(0);b.Background=Brushes.Transparent;return b;
        }
        static Button ActionButton(string label,string icon,Action click,bool primary=false,bool flat=false)
        {
            var b=Btn("",click,primary);
            var stack=Horizontal(Icon(icon,17,false,primary?"brand":null));
            if(label!="")stack.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(7,0,0,0)});
            b.Content=stack;
            if(flat){b.BorderThickness=new Thickness(0);b.Background=Brushes.Transparent;b.Padding=new Thickness(9,0,9,0);}
            if(label==""){b.Width=36;b.Padding=new Thickness(0);}
            return b;
        }
        static MenuItem Option(string name,Action click)
        {
            var item=new MenuItem{Header=name,Padding=new Thickness(10,6,10,6)};
            item.Click+=delegate{click();};return item;
        }
        static void Drop(Button button,params MenuItem[] items)
        {
            var popup=new ContextMenu{PlacementTarget=button,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
            foreach(var item in items)popup.Items.Add(item);
            button.Click+=delegate{popup.IsOpen=true;};
        }
        static Border Pill(string label,string color=Slate)
        {
            var pill=Pad(Text(label,12,color,true),10,5);
            pill.Background=Ink(color==Orange?"#FFF1E5":"#EEF1F6");pill.CornerRadius=new CornerRadius(14);
            pill.VerticalAlignment=VerticalAlignment.Center;pill.HorizontalAlignment=HorizontalAlignment.Left;return pill;
        }
        void SetupWorkspace()
        {
            MainWindow.Width=Math.Min(SystemParameters.WorkArea.Width,MainWindow.Width);
            MainWindow.Height=Math.Min(SystemParameters.WorkArea.Height,MainWindow.Height);
            InitializeUpdates();
            consentTimer.Tick+=delegate{UpdateConsent();};
            Find<Button>("CancelConsent").Click+=delegate{
                if(consent!=null)consent.Cancel();
                Find<Button>("CancelConsent").IsEnabled=false;
            };
            toastTimer.Tick+=delegate{toastTimer.Stop();Find<Border>("Toast").Visibility=Visibility.Collapsed;};
            MainWindow.SizeChanged+=(s,e)=>{
                if(state!=null && !busy && !modal && !choosingPool && LayoutBand(e.PreviousSize.Width)!=LayoutBand(e.NewSize.Width))Render();
            };
        }
        static int LayoutBand(double width){return width<1200?0:width<1440?1:2;}
        bool Narrow {get{return LayoutBand(MainWindow.ActualWidth)==0;}}
        bool RefreshDue()
        {
            if(state.refreshSeconds==0 || Files.Now-lastRefresh<state.refreshSeconds*1000L)return false;
            lastRefresh=Files.Now;return true;
        }
        void Rail(int index,string label,string icon,bool selected)
        {
            var symbol=Icon(icon,21,selected);symbol.Margin=new Thickness(0,0,12,0);
            var heading=Text(label,15,selected?Orange:"#49556B",selected);
            var content=Horizontal(symbol,heading);
            if(index==1 && state.pools.Length>0){
                var badge=Pad(Text(state.pools.Length.ToString(),12,"#49556B",true),7,1);
                badge.Background=Ink("#EEF1F6");badge.CornerRadius=new CornerRadius(7);
                badge.Margin=new Thickness(27,0,0,0);content.Children.Add(badge);
            }
            if(index==-1)content.Children.Add(Pad(Icon(advanced?"CaretUp":"CaretDown",14),29,0));
            var b=Flat(content,()=>{if(index<0){advanced=!advanced;Render();}else Navigate(index);});
            b.HorizontalContentAlignment=HorizontalAlignment.Left;b.HorizontalAlignment=HorizontalAlignment.Stretch;
            b.Height=46;b.Padding=new Thickness(15,0,0,0);b.Margin=new Thickness(0,0,0,5);
            if(selected)b.Background=Ink("#FFF1E5");
            nav.Children.Add(b);
        }
        async void ChangeTheme(string theme)
        {
            await Send(new{action="appearance",theme});
        }
        void RenderWorkspace()
        {
            timer.Interval=TimeSpan.FromSeconds(page==3?5:10);
            choosingPool=false;
            poolOrder=state.poolOrder;
            UpdatePalette();
            nav.Children.Clear();toolbar.Children.Clear();body.Children.Clear();
            Find<Image>("Brand").Source=Bitmap("PlugsConnectedbrand");
            Find<System.Windows.Shapes.Ellipse>("ServiceDot").Fill=Ink(Green);
            var engine=Find<TextBlock>("Engine");engine.Text="管理服务正常";engine.Foreground=Ink(Slate);
            string versionFile=System.IO.Path.Combine(root,"desktop-version.txt");
            Find<TextBlock>("Version").Text=System.IO.File.Exists(versionFile)?"v"+System.IO.File.ReadAllText(versionFile).Trim():"Windows";
            UpdateStatus();
            var theme=Flat(null,delegate{});theme.Padding=new Thickness(8,8,8,8);
            theme.Content=Horizontal(Icon(state.theme=="dark"?"Moon":state.theme=="light"?"Sun":"Desktop",17),
                Pad(Text(state.theme=="dark"?"深色":state.theme=="light"?"浅色":"跟随系统",13,"#49556B"),8,0),Icon("CaretDown",14));
            theme.ToolTip="外观";
            Drop(theme,Option("跟随系统",()=>ChangeTheme("system")),Option("浅色",()=>ChangeTheme("light")),Option("深色",()=>ChangeTheme("dark")));
            toolbar.Children.Add(theme);
            var refresh=ActionButton("","ArrowClockwise",async ()=>{
                await Send(new {action=page==3?"scan":"snapshot"});
                if(page==8 || page==10)RefreshHealth();if(page==9)RefreshAudit();
            },false,true);refresh.ToolTip="刷新";toolbar.Children.Add(refresh);
            var exit=ActionButton("","SignOut",async ()=>{
                if(state.login && Confirm("清除本机记住的登录信息并退出？"))await Send(new {action="forget"});
                else if(state.login)return;
                Quit();
            },false,true);exit.ToolTip=state.login?"退出登录并关闭应用":"退出应用";toolbar.Children.Add(exit);
            Rail(0,"首页","House",page==0);Rail(1,"我的代理","Stack",page==1);
            Rail(2,"订阅与节点","LinkSimple",page==2 || page==5 || page==10);
            Rail(3,"设备接入","Devices",page==3 || page==4);Rail(6,"设置","GearSix",page==6 || page==7);
            nav.Children.Add(Pad(new Border(),0,11));Rail(-1,"高级工具","SlidersHorizontal",false);
            if(advanced){Rail(8,"运行监控","ChartLine",page==8);Rail(9,"操作记录","ClockCounterClockwise",page==9);}
            switch(page){
                case 0: case 1: ProxyPage();break;
                case 2: case 10: CatalogPage();break;
                case 3: case 4: AccessPage();break;
                case 5: PageTitle("入口观察",Btn("返回订阅管理",()=>Navigate(2)));Entries();break;
                case 6: case 7: Preferences();break;
                case 8: MonitorPage();break;
                case 9: ActivityLog();break;
            }
        }
        void PageTitle(string label,params FrameworkElement[] actions)
        {
            var row=Row(Text(label,26,Navy,true),actions);row.Margin=new Thickness(0,0,0,22);body.Children.Add(row);
        }
        void Tabs(string title,string a,string b,int first,int second,string iconA,string iconB)
        {
            TabHeading(title,TabButton(a,iconA,page==first,()=>Navigate(first)),TabButton(b,iconB,page==second,()=>Navigate(second)));
        }
        static Button TabButton(string label,string icon,bool active,Action click)
        {
            var caption=Pad(Text(label,14,active?Orange:"#49556B",active),7,0);
            var button=Flat(icon==null?(UIElement)caption:Horizontal(Icon(icon,17,active),caption),click);
            button.Height=38;button.Padding=new Thickness(17,0,10,0);
            if(active)button.Background=Ink("#FFF1E5");return button;
        }
        void TabHeading(string title,params Button[] buttons)
        {
            var tabs=Surface(Horizontal(buttons),4,4);
            tabs.Margin=new Thickness(24,0,0,0);tabs.CornerRadius=new CornerRadius(12);
            if(title=="")tabs.Margin=new Thickness(0);
            var heading=title==""?Horizontal(tabs):Horizontal(Text(title,26,Navy,true),tabs);heading.Margin=new Thickness(0,0,0,20);body.Children.Add(heading);
        }
    }
}
