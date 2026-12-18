using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace ProxyPortManager
{
    internal static partial class Installer
    {
        static string action, packageFile;
        static bool auto;
        static int wait;
        static int result;
        static bool detached=false;
        static string destination;
        static bool? desktop;
        static Package embedded;

        static string TemporaryDirectory { get { return Layout.Sandbox ? Layout.Home : Path.GetTempPath(); } }

        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                if (Layout.Sandbox)
                    Console.SetOut(new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)){AutoFlush=true});
                Parse(args);
                if (wait != 0)
                {
                    try
                    {
                        using (var parent = Process.GetProcessById(wait))
                            Package.Check(parent.WaitForExit(60000),"等待应用退出超时。");
                    }
                    catch (ArgumentException) {}
                }
                // A shortcut or the app itself can start maintenance with the
                // installation folder as its working directory, locking it.
                if(action=="rollback" || action=="uninstall")
                    Environment.CurrentDirectory=TemporaryDirectory;
                if(!detached && (action=="uninstall" || action=="rollback") &&
                    !Layout.Same(Path.GetPathRoot(Layout.Install),Path.GetPathRoot(TemporaryDirectory)))
                {
                    // An in-use exe cannot be renamed to another volume. Run a verified
                    // temporary copy once, after the installed launcher has exited.
                    var helper=Path.Combine(TemporaryDirectory,"ppm-maintenance-"+Guid.NewGuid().ToString("N")+".exe");
                    File.Copy(Layout.Launcher,helper);
                    string argsCopy="--"+action+" --copy "+Process.GetCurrentProcess().Id+(auto?" --resume":"");
                    using(Process.Start(new ProcessStartInfo(helper,argsCopy){UseShellExecute=false,WorkingDirectory=TemporaryDirectory})){}
                    return 0;
                }
                bool owns;
                using (var gate = new Mutex(true,Layout.Instance + ".Maintenance",out owns))
                {
                    Package.Check(owns,"正在进行其他安装或维护操作。");
                    Deployment.RecoverInterrupted();
                    if (action == "open") Deployment.Open();
                    else if (Layout.Sandbox)
                    {
                        if(action=="install"){
                            destination=Environment.GetEnvironmentVariable("PPM_SETUP_TEST_DESTINATION");
                            var shortcut=Environment.GetEnvironmentVariable("PPM_SETUP_TEST_DESKTOP");
                            if(shortcut!=null)desktop=shortcut=="1";
                        }
                        Console.WriteLine(Execute(Console.WriteLine));
                    }
                    else Show();
                }
                return result;
            }
            catch (Exception error)
            {
                string reason = error.GetBaseException().Message;
                if (Layout.Sandbox) Console.WriteLine("FAILED " + reason);
                else MessageBox.Show(reason,Layout.Product,MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }

        static void Parse(string[] args)
        {
            int n = args.Length;
            if (n >= 2 && args[n-2] == "--wait")
            {
                Package.Check(Int32.TryParse(args[n-1],out wait) && wait > 0,"无效的进程编号。");
                n -= 2;
            }
            auto = wait > 0;
#if SETUP
            Package.Check(n == 0,"安装程序不接受外部文件。");
            action = "install";
            packageFile = null;
#else
            string exe=Assembly.GetExecutingAssembly().Location;
            if((n==3 || n==4) && args[1]=="--copy" && (args[0]=="--uninstall" || args[0]=="--rollback")){
                Package.Check(Int32.TryParse(args[2],out wait) && wait>0 && (n==3 || args[3]=="--resume") &&
                    Layout.Same(Path.GetDirectoryName(exe),TemporaryDirectory.TrimEnd('\\')) &&
                    Package.Digest(exe)==Package.Digest(Layout.Launcher),"无效的维护程序。");
                detached=true;auto=n==4;n=1;
            }
            Package.Check(detached || Layout.Same(exe,Layout.Launcher),
                "请从安装位置运行桌面版。");
            if (n == 0) action = "open";
            else if (n == 1 && args[0] == "--uninstall") action = "uninstall";
            else if (n == 1 && args[0] == "--rollback") action = "rollback";
            else if (n == 2 && args[0] == "--update")
            {
                action = "update";
                packageFile = Path.GetFullPath(args[1]);
            }
            else throw new ArgumentException("无法识别的操作。");
#endif
        }

        static string Execute(Action<string> status)
        {
            if (action == "uninstall")
            {
                status("正在移除本用户安装的程序和快捷方式…");
                Deployment.Uninstall();
                return "已卸载程序。用户数据和历史副本已保留。";
            }
            Package package = embedded;
            if (action != "rollback" && package==null)
            {
                status("正在验证更新签名和 SHA-256 摘要…");
                var input = action == "install" ? Assembly.GetExecutingAssembly().GetManifestResourceStream("Desktop.ppm") :
                    (Stream)File.OpenRead(packageFile);
                package = Package.Read(input);
            }
            var version = Deployment.Switch(package,action == "install",status,destination:destination,desktop:desktop);
            return (action == "rollback" ? "已回退至 " : "已安装 ") + version;
        }

        static void Show()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if(action=="install")
                embedded=Package.Read(Assembly.GetExecutingAssembly().GetManifestResourceStream("Desktop.ppm"));
            using(var form=new Wizard())Application.Run(form);
        }
    }
}
