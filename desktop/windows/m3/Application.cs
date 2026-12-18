using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Microsoft.Win32;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        string maintenance;

        static string InstalledProfile()
        {
            var current = Layout.Read().Current;
            if (current == null || !String.Equals(Layout.Files(current),AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase))
                throw new IOException("请使用开始菜单中的 Proxy Port Manager 打开当前版本。");
            return Layout.Profile(current);
        }

        // Only a newly staged slot can run headless. No API, login session,
        // background scheduler or ADB commands are enabled during this check.
        static int CheckInstall()
        {
            try
            {
                string root = AppDomain.CurrentDomain.BaseDirectory;
                var trial = new Release { Id = new DirectoryInfo(root).Name };
                // A new install path becomes committed only after this check succeeds.
                if(File.Exists(Layout.Pending)){
                    string[] journal=File.ReadAllLines(Layout.Pending);
                    if(journal.Length>=3 && journal[0]==trial.Id)Layout.UseDirectory(journal[2]);
                }
                if (!String.Equals(Layout.Files(trial),root.TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)) return 4;
                var active = Layout.Read();
                if ((active.Current != null && active.Current.Id == trial.Id) ||
                    (active.Previous != null && active.Previous.Id == trial.Id)) return 5;
                using (var probe = new Session(root))
                {
                    using (var layout = typeof(DesktopApp).Assembly.GetManifestResourceStream("Window.xaml"))
                    {
                        var window = (Window)System.Windows.Markup.XamlReader.Load(layout);
                        if (window.FindName("Body") == null) return 8;
                    }
                    var result = probe.StartAsync(Layout.Profile(trial),true,true).GetAwaiter().GetResult();
                    return result.@event == "stopped" && result.pending == 0 ? 0 : 6;
                }
            }
            catch { return 7; }
        }

        void ReleaseControls()
        {
            var pointer = Layout.Read();
            var previous = pointer.Previous;
            var rollback = Btn("回退版本",() => {
                if (previous == null || !Confirm("回退到 " + previous.Version +
                    " 并恢复升级前的完整数据？本版新增的数据会单独保留，不会合并。")) return;
                maintenance = "--rollback";
                Quit();
            });
            rollback.IsEnabled = !verify && previous != null;
            var update = Btn("选择更新包",ChooseUpdate,true);
            update.IsEnabled = !verify;
            string version = pointer.Current == null ? "Windows" : pointer.Current.Version;
            var description = previous == null ? "暂无可回退版本" : "可恢复到 " + previous.Version + " 及当时的数据";
            var controls = Column(Row(Title("桌面版  " + version),rollback,update),
                Detail(description + "。选择本地 .ppm 文件后先验证签名，退出应用再更新。"));
#if M7
            controls.Children.Add(Btn("在线更新", ShowUpdates));
#endif
            body.Children.Add(Card(controls));
        }

        void ChooseUpdate()
        {
            var picker = new OpenFileDialog { Title = "选择桌面更新包",Filter = "桌面更新包 (*.ppm)|*.ppm" };
            modal = true;
            try { if (picker.ShowDialog(MainWindow) != true) return; }
            finally { modal = false; }
            InstallUpdate(picker.FileName);
        }

#if M7
        async void InstallUpdate(string file, DesktopUpdate online = null)
#else
        async void InstallUpdate(string file)
#endif
        {
            if (verify || busy || modal || quitting) return;
            Working(true);
            Notice("正在核对版本、签名和更新包摘要…");
            string version;
            try
            {
                var current = Layout.Read().Current;
#if M7
                if (online != null)
                {
                    await Task.Run(() => online.Validate(file));
                    version = online.Version;
                }
                else
#endif
                version = await Task.Run(() => Package.Read(File.OpenRead(file)).Info.Version);
                Package.Check(Package.Parse(version) > Package.Parse(current.Version),"请选择高于当前版本的更新包。");
            }
            catch (Exception e)
            {
#if M7
                if (online != null) { readyFile = null; UpdateStatus(); }
#endif
                Notice(e.Message,true);
                return;
            }
            finally
            {
                Working(false);
                if (quitting) Finish();
            }
            if (quitting || !Confirm("已通过签名检查。退出并升级到 " + version +
                "？代理将短暂中断。安装器会备份数据、检查新版本并保留回退点，完成后自动重启。")) return;
            maintenance = "--update \"" + file + "\"";
            Quit();
        }

        void RunMaintenance()
        {
            if (maintenance == null || verify) return;
            try
            {
                using (var self = Process.GetCurrentProcess())
#if M7
                    if(maintenance.StartsWith("--adopt ",StringComparison.Ordinal))
                        Process.Start(new ProcessStartInfo(Path.Combine(root,Layout.Exe),maintenance+" --wait "+self.Id){
                            UseShellExecute=false,WorkingDirectory=root,CreateNoWindow=true});
                    else
#endif
                    Process.Start(new ProcessStartInfo(Layout.Launcher,maintenance + " --wait " + self.Id) {
                        UseShellExecute = false, WorkingDirectory = Layout.Install
                    });
            }
            catch (Exception e) { MessageBox.Show(e.Message,"无法启动更新程序"); }
        }
    }
}
