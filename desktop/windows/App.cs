using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace ProxyPortManager
{
    internal sealed class DesktopApp : Application
    {
        enum Phase { Starting, Ready, Checking, Stopping, Stopped, Failed }
        readonly string root = AppDomain.CurrentDomain.BaseDirectory;
        readonly bool verifying;
        readonly DispatcherTimer deadline = new DispatcherTimer();
        Forms.NotifyIcon tray;
        Forms.ContextMenuStrip menu;
        WorkerSession session;
        Phase phase;
        bool quitting;
        bool allowClose;
        string endpoint;
        string version;
        int corePid;

        [STAThread]
        static int Main(string[] args)
        {
            // One M0 instance per interactive session. Its three ports are fixed.
            const string name = @"Local\ProxyPortManager.Windows.M0";
            using (var activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate"))
            {
                bool first;
                using (var mutex = new Mutex(true, name, out first))
                {
                    if (!first) { activate.Set(); return 0; }
                    try
                    {
                        var app = new DesktopApp(args.Length == 1 && args[0] == "--verify");
                        var listener = ThreadPool.RegisterWaitForSingleObject(activate,
                            delegate { app.Dispatcher.BeginInvoke(new Action(app.Restore)); }, null, -1, false);
                        try { return app.Run(); }
                        finally { listener.Unregister(null); }
                    }
                    catch (Exception error)
                    {
                        string reason = error.GetBaseException().Message;
                        if (args.Length != 0) Console.Error.WriteLine(reason);
                        else MessageBox.Show(reason, "桌面版启动失败", MessageBoxButton.OK, MessageBoxImage.Error);
                        return 1;
                    }
                }
            }
        }

        DesktopApp(bool verify)
        {
            verifying = verify;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        T Find<T>(string name) where T : FrameworkElement { return (T)MainWindow.FindName(name); }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            using (Stream layout = Assembly.GetExecutingAssembly().GetManifestResourceStream("MainWindow.xaml"))
                MainWindow = (Window)XamlReader.Load(layout);
            MainWindow.Closing += Closing;
            MainWindow.StateChanged += delegate {
                if (MainWindow.WindowState == WindowState.Minimized) Minimize();
            };
            Find<Button>("Toggle").Click += delegate { Toggle(); };
            Find<Button>("Probe").Click += delegate { Probe(); };
            Find<Button>("Copy").Click += delegate { Copy(); };
            Find<Button>("ToTray").Click += delegate { Minimize(); };
            deadline.Tick += delegate { Failed("等待测试池超时，请检查本机端口后重试。"); };

            menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开窗口", null, delegate { Restore(); });
            menu.Items.Add("复制测试池地址", null, delegate { Copy(); });
            menu.Items.Add("重新检测", null, delegate { Probe(); });
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出", null, delegate { Quit(); });
            tray = new Forms.NotifyIcon {
                Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location),
                ContextMenuStrip = menu, Visible = !verifying
            };
            tray.DoubleClick += delegate { Restore(); };
            if (verifying) Verification.Attach(MainWindow, menu);
            MainWindow.Show();
            StartPool();
        }

        void Minimize()
        {
            if (quitting) return;
            MainWindow.Hide();
            Report("hidden");
        }

        void Restore()
        {
            if (quitting || MainWindow == null) return;
            MainWindow.Show();
            MainWindow.WindowState = WindowState.Normal;
            if (!verifying) MainWindow.Activate();
            Report("activated");
        }

        void Toggle()
        {
            if (quitting) return;
            if (phase == Phase.Stopped || phase == Phase.Failed) StartPool();
            else if (phase == Phase.Ready) StopPool();
        }

        async void StartPool()
        {
            version = null;
            corePid = 0;
            endpoint = null;
            WorkerSession current = null;
            try
            {
                current = session = new WorkerSession(root);
                ShowState(Phase.Starting, "正在启动内核并验证本机回环…");
                await current.RunAsync(status => {
                    if (current != session || quitting || phase == Phase.Stopping) return;
                    if (status.@event == "error") { Failed(status.message); return; }
                    version = status.version;
                    endpoint = status.endpoint;
                    corePid = status.corePid;
                    ShowState(Phase.Ready, String.Format("回环检测通过    ·    {0} ms    ·    {1:HH:mm:ss}", status.latency, DateTime.Now));
                });
                if (current == session && !quitting && phase != Phase.Stopping)
                    Failed("工作进程已退出，请重新启动测试池。");
            }
            catch (Exception error)
            {
                if (current == session && !quitting && phase != Phase.Stopping)
                    Failed("无法启动工作进程，请检查运行文件。" + error.GetBaseException().Message);
            }
        }

        void Failed(string message)
        {
            if (session != null) session.Dispose();
            session = null;
            ShowState(Phase.Failed, message);
        }

        async void Probe()
        {
            if (quitting || phase != Phase.Ready) return;
            var current = session;
            ShowState(Phase.Checking, "正在通过测试池检查本机回环…");
            try { await current.ProbeAsync(); }
            catch (Exception) { if (current == session && !quitting) Failed("无法连接工作进程，请重试。"); }
        }

        async void Copy()
        {
            if (phase != Phase.Ready) return;
            var label = Find<TextBlock>("CopyLabel");
            try { Clipboard.SetText(endpoint); label.Text = "已复制"; }
            catch (System.Runtime.InteropServices.ExternalException) { label.Text = "请重试"; }
            await Task.Delay(1400);
            label.Text = "复制";
        }

        static Brush Paint(string hex) { return (Brush)new BrushConverter().ConvertFromString(hex); }

        void ShowState(Phase next, string detail)
        {
            deadline.Stop();
            phase = next;
            if (next == Phase.Starting || next == Phase.Checking)
            {
                deadline.Interval = TimeSpan.FromSeconds(next == Phase.Starting ? 22 : 8);
                deadline.Start();
            }
            bool ready = next == Phase.Ready;
            bool failed = next == Phase.Failed;
            bool idle = next == Phase.Stopped || failed;
            string title;
            switch (next)
            {
                case Phase.Starting: title = "启动中"; break;
                case Phase.Ready: title = "运行正常"; break;
                case Phase.Checking: title = "检测中"; break;
                case Phase.Stopping: title = "正在停止"; break;
                case Phase.Stopped: title = "已停止"; break;
                default: title = "启动或检测失败"; break;
            }
            var ink = Paint(ready ? "#06755D" : failed ? "#B83B32" : idle ? "#5E6E84" : "#A65413");
            var tint = Paint(ready ? "#E2F7EF" : failed ? "#FFECEA" : idle ? "#E4EAF2" : "#FFF0E1");
            var state = Find<TextBlock>("StateLabel");
            state.Text = title;
            state.Foreground = Find<Ellipse>("Dot").Fill = ink;
            Find<Border>("Badge").Background = tint;
            Find<TextBlock>("Endpoint").Text = endpoint ?? "127.0.0.1:29475";
            Find<TextBlock>("Detail").Text = detail;
            Find<TextBlock>("Detail").Foreground = failed ? ink : Paint("#516883");
            Find<TextBlock>("Version").Text = "独立测试环境    /    Mihomo " + (version ?? "—");
            Find<Border>("HostNode").Background = Paint("#EAF0F8");
            Find<Border>("CoreNode").Background = Find<Border>("ProbeNode").Background = tint;
            Find<System.Windows.Shapes.Path>("CoreIcon").Stroke = Find<System.Windows.Shapes.Path>("ProbeIcon").Stroke = ink;
            Find<System.Windows.Shapes.Path>("ProbeIcon").Data = Geometry.Parse(
                "M 21,12 A 9,9 0 1 1 3,12 A 9,9 0 1 1 21,12 " +
                (ready ? "M 8,12 L 11,15 L 16,9" : failed ? "M 12,7 V 13 M 12,16 V 16.2" : "M 8,12 H 16"));
            Find<Rectangle>("Route").Stroke = Paint(ready ? "#83C6B7" : "#D7E0EC");
            Find<Button>("Copy").IsEnabled = Find<Button>("Probe").IsEnabled = ready;
            Find<TextBlock>("ProbeLabel").Text = next == Phase.Checking ? "检测中" : "重新检测";
            Find<Button>("Toggle").Content = failed ? "重试启动" : idle ? "启动测试池" : "停止测试池";
            Find<Button>("Toggle").IsEnabled = ready || idle;
            menu.Items[1].Enabled = menu.Items[2].Enabled = ready;
            tray.Text = "代理端口管理 · M0 · " + title;
            Report(next.ToString().ToLowerInvariant());
        }

        void Report(string action)
        {
            if (verifying) Verification.Report(action, session == null ? 0 : session.ProcessId, corePid,
                Find<TextBlock>("Detail").Text);
        }

        Task shutdown;
        async Task ReleasePool()
        {
            var current = session;
            if (current == null) return;
            ShowState(Phase.Stopping, "正在释放测试端口…");
            await current.StopAsync();
            session = null;
            corePid = 0;
            if (!quitting) ShowState(Phase.Stopped, "测试池已停止，本机测试端口已释放。");
        }

        async void StopPool()
        {
            shutdown = ReleasePool();
            await shutdown;
        }

        void Closing(object sender, CancelEventArgs e)
        {
            if (allowClose) return;
            e.Cancel = true;
            Dispatcher.BeginInvoke(new Action(Quit));
        }

        async void Quit()
        {
            if (quitting) return;
            quitting = true;
            if (shutdown != null) await shutdown;
            await ReleasePool();
            allowClose = true;
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            if (session != null) session.Dispose();
            if (tray != null) { tray.Visible = false; tray.Icon.Dispose(); tray.Dispose(); }
            if (menu != null) menu.Dispose();
            base.OnExit(e);
        }
    }
}
