using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using InstallLayout=ProxyPortManager.Layout;

namespace ProxyPortManager
{
    internal static partial class Installer
    {
        internal sealed class Wizard : Form
        {
            enum Step { Welcome, Folder, Tasks, Ready, Working, Finished, Failed }
            const string NameText=InstallLayout.Product;
            const int W=560,H=416;
            readonly Panel page=new Panel();
            readonly Button back=new Button(),next=new Button(),cancel=new Button();
            readonly TextBox folder=new TextBox();
            readonly CheckBox shortcut=new CheckBox(),launch=new CheckBox();
            readonly Label stage=new Label(),problem=new Label();
            readonly ProgressBar progress=new ProgressBar();
            readonly bool setup=action=="install",uninstall=action=="uninstall";
            readonly string operation,version,existing;
            readonly bool retained;
            readonly Font heading,large;
            readonly Bitmap logo;
            readonly float scale;
            Step current;
            bool complete;

            internal Wizard()
            {
                var pointer=InstallLayout.Read();
                bool installed=Deployment.HasInstallation && pointer.Current!=null;
                existing=pointer.Current==null?null:pointer.Current.Version;
                retained=!installed && existing!=null;
                version=setup?embedded.Info.Version:action=="rollback" && pointer.Previous!=null?pointer.Previous.Version:existing;
                operation=uninstall?"卸载":action=="rollback"?"回退":!setup?"更新":!installed?"安装":
                    version==existing?"修复":"升级";
                if(setup && existing!=null)Package.Check(Package.Parse(version)>=Package.Parse(existing),
                    "此安装包为 "+version+"，本机已有 "+existing+" 的数据。请使用相同或更高版本的安装包。");
                Text=NameText+" "+(uninstall?"卸载程序":"安装向导");
                StartPosition=FormStartPosition.CenterScreen;
                FormBorderStyle=FormBorderStyle.FixedDialog;
                MaximizeBox=false;
                AutoScaleMode=AutoScaleMode.None;
                Font=new Font("Microsoft YaHei UI",9F);
                heading=new Font(Font.FontFamily,10,FontStyle.Bold);
                large=new Font(Font.FontFamily,14,FontStyle.Bold);
                using(var g=CreateGraphics())scale=g.DpiX/96F;
                // icon.ps1 writes PNG-compressed ICO frames. GDI+ Icon.ToBitmap
                // interprets some of these as raw bitmaps on .NET Framework.
                Icon=Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);
                using(var reader=new BinaryReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("Wizard.ico"))){
                    reader.BaseStream.Position=4;
                    int count=reader.ReadUInt16();
                    reader.BaseStream.Position=6+16*(count-1)+8;
                    int bytes=reader.ReadInt32(),offset=reader.ReadInt32();
                    reader.BaseStream.Position=offset;
                    using(var stream=new MemoryStream(reader.ReadBytes(bytes)))
                    using(var image=Image.FromStream(stream))logo=new Bitmap(image);
                }
                ClientSize=new Size(Px(W),Px(H));
                BackColor=SystemColors.Control;
                Place(this,page,0,0,W,360);
                Line(this,360);
                Place(this,back,266,374,88,28);
                Place(this,next,358,374,88,28);
                Place(this,cancel,458,374,88,28);
                back.Text="< 上一步(&B)";
                cancel.Text="取消";
                AcceptButton=next;CancelButton=cancel;
                shortcut.Text="创建桌面快捷方式(&D)";
                shortcut.Checked=!installed || Deployment.HasDesktop;
                launch.Text="运行 "+NameText+"(&R)";
                launch.Checked=true;
                folder.Text=InstallLayout.SuggestedInstall;
                folder.AccessibleName="目标文件夹";
                folder.TextChanged+=delegate{problem.Text="";};
                back.Click+=delegate{Previous();};
                next.Click+=delegate{Advance();};
                cancel.Click+=delegate{Close();};
                FormClosing+=(sender,e)=>{if(current==Step.Working)e.Cancel=true;};
                Shown+=delegate{if(auto)Advance();};
                Render(auto?Step.Ready:Step.Welcome);
            }

            int Px(int n){return (int)Math.Round(n*scale);}
            void Place(Control parent,Control item,int x,int y,int width,int height)
            {
                item.SetBounds(Px(x),Px(y),Px(width),Px(height));
                parent.Controls.Add(item);
            }
            Label Caption(Control parent,string text,int x,int y,int width,int height,Font face=null)
            {
                var label=new Label{Text=text,Font=face??Font,AutoEllipsis=true,UseMnemonic=false,BackColor=Color.Transparent};
                Place(parent,label,x,y,width,height);
                return label;
            }
            void Line(Control parent,int y)
            {
                Place(parent,new Label{BorderStyle=BorderStyle.Fixed3D},0,y,W,2);
            }
            void Banner(string title,string subtitle)
            {
                var header=new Panel{BackColor=Color.White};
                Place(page,header,0,0,W,72);
                Caption(header,title,24,13,448,25,heading);
                Caption(header,subtitle,40,39,442,25);
                Place(header,new PictureBox{Image=logo,SizeMode=PictureBoxSizeMode.Zoom},491,12,46,46);
                Line(page,72);
            }
            void Cover(string title,string detail)
            {
                page.BackColor=Color.White;
                var side=new Panel();
                side.Paint+=(sender,args)=>{
                    var g=args.Graphics;
                    g.SmoothingMode=SmoothingMode.AntiAlias;
                    using(var bg=new LinearGradientBrush(side.ClientRectangle,Color.FromArgb(26,46,76),Color.FromArgb(51,93,144),70F))
                        g.FillRectangle(bg,side.ClientRectangle);
                    using(var pen=new Pen(Color.FromArgb(40,255,255,255),Px(1))){
                        for(int i=0;i<6;i++)g.DrawEllipse(pen,Px(-90+i*12),Px(204+i*12),Px(290),Px(290));
                    }
                    g.DrawImage(logo,Px(37),Px(47),Px(80),Px(80));
                };
                Place(page,side,0,0,154,360);
                Caption(page,title,182,30,354,81,large);
                Caption(page,detail,184,122,345,165);
            }

            void Render(Step step,string message=null)
            {
                current=step;
                page.SuspendLayout();
                foreach(var reusable in new Control[]{folder,shortcut,launch,problem,stage,progress})
                    if(reusable.Parent!=null)reusable.Parent.Controls.Remove(reusable);
                while(page.Controls.Count>0)page.Controls[0].Dispose();
                page.BackColor=SystemColors.Control;
                problem.Text="";
                back.Visible=step==Step.Folder || step==Step.Tasks || step==Step.Ready || step==Step.Failed;
                back.Enabled=true;
                cancel.Visible=step!=Step.Finished;
                cancel.Enabled=next.Enabled=step!=Step.Working;
                next.Text="下一步(&N) >";
                switch(step){
                    case Step.Welcome:
                        var intro=setup ? (existing==null?"此向导将在你的电脑上安装 "+NameText+" "+version+"。":
                            (retained?"检测到已保留的配置，来源版本 ":"检测到本机版本 ")+existing+"。\r\n目标版本 "+version+"。\r\n\r\n将保留已有的订阅、节点、代理池和用户设置。"):
                            uninstall?"将移除程序和快捷方式。重新安装时可继续使用原有订阅、代理池和历史数据。":
                            action=="rollback"?"将恢复上次升级前的程序和数据。升级后新增的内容会单独保留。":"将验证更新包，并在更新前备份本机配置。";
                        Cover((setup?"欢迎使用 ":operation+" ")+NameText+"\r\n"+(setup?operation+"向导":""),intro+
                            "\r\n\r\n请先保存正在进行的操作并退出桌面应用。");
                        Caption(page,"单击“下一步”继续。",184,304,340,32);
                        break;
                    case Step.Folder:
                        Banner("选择目标位置","将 "+NameText+" 安装到哪个文件夹？");
                        Caption(page,"程序将安装在下列文件夹中。若要选择其他位置，请单击“浏览”。",34,109,488,47);
                        Place(page,folder,34,162,393,26);
                        var browse=new Button{Text="浏览(&R)…"};
                        Place(page,browse,435,159,91,29);
                        browse.Click+=delegate{Browse();};
                        Caption(page,"程序文件可以移动到其他磁盘。个人配置仍保存在当前 Windows 用户目录。",34,208,492,54);
                        problem.ForeColor=Color.Firebrick;
                        Place(page,problem,34,263,492,54);
                        Caption(page,"程序盘请预留至少 640 MB，数据盘另需一份用户数据副本的空间。",34,321,502,32);
                        break;
                    case Step.Tasks:
                        Banner("选择附加任务","选择安装期间需要执行的任务。");
                        Caption(page,"快捷方式",36,109,456,24,heading);
                        Place(page,shortcut,52,145,440,26);
                        Caption(page,"安装程序会在开始菜单中创建快捷方式，仅对当前用户生效。\r\n\r\n不会注册开机启动项、Windows 服务或计划任务。",36,193,484,110);
                        break;
                    case Step.Ready:
                        Banner("准备"+operation,"确认以下选项后，单击“"+operation+"”开始。");
                        string summary=setup?"目标版本    "+version+"\r\n目标位置    "+folder.Text+
                            "\r\n\r\n开始菜单快捷方式    创建\r\n桌面快捷方式    "+(shortcut.Checked?"创建":"不创建")+
                            "\r\n\r\n"+(existing==null?"仅为当前 Windows 用户安装。":"将先备份并核对现有用户数据。"):
                            uninstall?"将移除程序和快捷方式。订阅、代理池、设置和历史数据会保留在当前 Windows 用户目录，重装后可继续使用。":
                            action=="rollback"?"将回退到 "+version+"，并还原升级前的配置。":"更新包\r\n"+packageFile;
                        Place(page,new TextBox{Multiline=true,ReadOnly=true,BackColor=SystemColors.Window,Text=summary,
                            ScrollBars=ScrollBars.Vertical,TabStop=false},32,99,496,225);
                        next.Text=operation+"(&I)";
                        break;
                    case Step.Working:
                        Banner("正在"+operation,"请等待安装程序完成操作。");
                        stage.Text="正在检查安装环境…";
                        Place(page,stage,34,134,492,50);
                        progress.Value=0;
                        Place(page,progress,34,191,492,22);
                        next.Text=operation+"中";
                        break;
                    case Step.Finished:
                        complete=true;
                        Cover(NameText+"\r\n"+operation+"完成",message+"\r\n\r\n"+(uninstall?"":"可从开始菜单打开应用。\r\n\r\n")+"单击“完成”退出向导。");
                        if(!uninstall)Place(page,launch,184,276,344,36);
                        next.Text="完成(&F)";
                        break;
                    case Step.Failed:
                        Banner(operation+"未完成","请检查以下问题。可以返回修改选项，或单击“重试”。");
                        Place(page,new TextBox{ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Text=message},32,105,496,196);
                        next.Text="重试(&R)";
                        break;
                }
                page.ResumeLayout(true);
                if(step==Step.Folder){folder.Focus();folder.Select(0,0);folder.ScrollToCaret();}
                else if(next.Enabled)next.Focus();
            }

            void Browse()
            {
                using(var dialog=new FolderBrowserDialog{Description="选择安装位置",ShowNewFolderButton=true,
                    SelectedPath=folder.Text,RootFolder=Environment.SpecialFolder.Desktop}){
                    if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                    var path=dialog.SelectedPath;
                    try{
                        if(!InstallLayout.Same(path,InstallLayout.Install) && Directory.GetFileSystemEntries(path).Length>0)
                            path=Path.Combine(path,NameText);
                        folder.Text=path;
                    }catch(Exception ex){problem.Text=ex.Message;}
                }
            }
            void Previous()
            {
                if(current==Step.Tasks)Render(Step.Folder);
                else if(current==Step.Ready && setup)Render(Step.Tasks);
                else if(current==Step.Failed && setup)Render(Step.Folder);
                else Render(Step.Welcome);
            }
            async void Advance()
            {
                switch(current){
                    case Step.Welcome: Render(setup?Step.Folder:Step.Ready);return;
                    case Step.Folder:
                        try{folder.Text=Deployment.ValidateDestination(folder.Text);}
                        catch(Exception e){problem.Text=e.GetBaseException().Message;return;}
                        Render(Step.Tasks);return;
                    case Step.Tasks: Render(Step.Ready);return;
                    case Step.Working:return;
                    case Step.Finished:
                        if(!uninstall && launch.Checked)OpenInstalled();
                        Close();return;
                }
                if(!RequestExit())return;
                if(setup){destination=folder.Text;desktop=shortcut.Checked;}
                Render(Step.Working);
                result=0;
                var updates=new Progress<string>(text=>{
                    if(current!=Step.Working)return;
                    stage.Text=text;
                    progress.Value=Math.Min(96,progress.Value+19);
                });
                try{
                    string message=await Task.Run(()=>{
                        for(int i=0;i<300;i++){
                            Mutex running;
                            if(!Mutex.TryOpenExisting(InstallLayout.Instance,out running))break;
                            running.Dispose();
                            if(i==0)((IProgress<string>)updates).Report("正在等待桌面应用正常退出，请确认应用中的提示…");
                            Thread.Sleep(200);
                        }
                        return Execute(((IProgress<string>)updates).Report);
                    });
                    progress.Value=100;
                    Render(Step.Finished,message);
                }catch(Exception ex){
                    result=1;
                    Render(Step.Failed,ex.GetBaseException().Message);
                }
                if(auto && Deployment.Installed()){
                    if(result!=0)MessageBox.Show(this,"维护未完成，将重新打开原版本。",Text);
                    OpenInstalled();
                    Close();
                }
            }

            bool RequestExit()
            {
                Mutex running;
                if(!Mutex.TryOpenExisting(InstallLayout.Instance,out running))return true;
                running.Dispose();
                if(MessageBox.Show(this,"桌面应用正在运行。是否请求正常退出，随后继续"+operation+"？\r\n\r\n退出会停止桌面代理。如有设备或会话，请在应用中确认。",Text,
                    MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return false;
                try{
                    var app=Path.Combine(InstallLayout.Files(InstallLayout.Read().Current),InstallLayout.Exe);
                    EventWaitHandle activate;
                    if(EventWaitHandle.TryOpenExisting(InstallLayout.Instance+".Activate",out activate))
                        using(activate)activate.Set();
                    foreach(var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(InstallLayout.Exe)))
                        using(process){
                            if(process.Id==Process.GetCurrentProcess().Id || !InstallLayout.Same(process.MainModule.FileName,app))continue;
                            for(int i=0;i<15 && process.MainWindowHandle==IntPtr.Zero;i++){Thread.Sleep(100);process.Refresh();}
                            if(!process.CloseMainWindow())break;
                            return true;
                        }
                }catch(Exception){ /* User can exit via the tray and retry. */ }
                MessageBox.Show(this,"请从托盘退出桌面应用后重试。",Text);
                return false;
            }

            void OpenInstalled()
            {
                try{Deployment.Open();}
                catch(Exception ex){MessageBox.Show(this,ex.GetBaseException().Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Error);}
            }
            protected override void Dispose(bool disposing)
            {
                if(disposing){
                    if(!complete && result==0)result=2;
                    foreach(var item in new Control[]{folder,shortcut,launch,problem,stage,progress})item.Dispose();
                    heading.Dispose();large.Dispose();logo.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
