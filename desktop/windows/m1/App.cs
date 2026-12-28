using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp : Application
    {
#if M7
        internal const string Stage = "M7";
        const int FirstPort = 29600;
#elif M6
        internal const string Stage = "M6";
        const int FirstPort = 29600;
#elif M5
        internal const string Stage = "M5";
        const int FirstPort = 29600;
#elif M4
        internal const string Stage = "M4";
        const int FirstPort = 29600;
#elif M3
        internal const string Stage = "M3";
        const int FirstPort = 29600;
#elif M2
        internal const string Stage = "M2";
        const int FirstPort = 29600;
#else
        internal const string Stage = "M1";
        const int FirstPort = 29500;
#endif
        static readonly string Range = FirstPort + "–" + (FirstPort + 99);
        readonly string root = AppDomain.CurrentDomain.BaseDirectory;
        readonly string directory;
        readonly bool verify;
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        Forms.NotifyIcon tray;
        Forms.ContextMenuStrip menu;
        Session session;
        FileStream profileLock;
        Snapshot state;
        bool busy, quitting, closed, resumeDue;
        int page;
        StackPanel body, toolbar, nav;

        [STAThread]
        static int Main(string[] args)
        {
#if M4
#if M7
            if(args.Length==4 && args[0]=="--adopt")return Session.ActivateMigration(args);
#endif
            if (args.Length == 4 && args[0] == "--stage") return Session.Stage(args[1],args[2],args[3]);
#endif
#if M3
            if (args.Length == 1 && args[0] == "--check-install") return CheckInstall();
#endif
            Guid test;
            string run = args.Length == 2 && args[0] == "--verify" && Guid.TryParseExact(args[1], "N", out test)
                ? args[1] : null;
            if (args.Length != 0 && run == null) return 2;
            string name = @"Local\ProxyPortManager.Windows." + Stage + (run == null ? "" : ".Verify");
#if M3
            if (run == null) name = Layout.Instance;
#endif
            using (var activate = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate"))
            {
                bool first;
                using (var mutex = new Mutex(true, name, out first))
                {
                    if (!first) { activate.Set(); return 0; }
                    try
                    {
                        var app = new DesktopApp(run);
                        var listener = ThreadPool.RegisterWaitForSingleObject(activate,
                            delegate { app.Dispatcher.BeginInvoke(new Action(app.Restore)); }, null, -1, false);
                        try { return app.Run(); }
                        finally { listener.Unregister(null); }
                    }
                    catch (Exception ex)
                    {
                        if (run != null) Console.Error.WriteLine(ex);
                        else MessageBox.Show(ex.GetBaseException().Message, "桌面版启动失败");
                        return 1;
                    }
                }
            }
        }

        DesktopApp(string run)
        {
            verify = run != null;
#if M3
            directory = verify && !(Layout.Sandbox && run == Layout.Test) ?
                Path.Combine(Layout.Home,"Proxy Port Manager","qa",run) : InstalledProfile();
#else
            directory = verify ? Path.Combine(root, "qa", run) :
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Proxy Port Manager", "desktop-" + Stage.ToLowerInvariant());
#endif
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
        }

        T Find<T>(string name) where T : FrameworkElement { return (T)MainWindow.FindName(name); }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
#if M7_REVIEW
            // The modal review pumps the dispatcher. Keep its fixture window and
            // never start a desktop session in the standalone visual review.
            if(verify)return;
#endif
            using (var layout = Assembly.GetExecutingAssembly().GetManifestResourceStream("Window.xaml"))
                MainWindow = (Window)XamlReader.Load(layout);
            Resources = MainWindow.Resources;
            MainWindow.Title = "Proxy Port Manager";
            Find<TextBlock>("Version").Text = "Windows";
            body = Find<StackPanel>("Body");
            toolbar = Find<StackPanel>("Toolbar");
            nav = Find<StackPanel>("Nav");
#if M7
            SetupWorkspace();
#endif
            MainWindow.Closing += (s, args) => {
                if (closed) return;
                args.Cancel = true;
                Dispatcher.BeginInvoke(new Action(Quit));
            };
            MainWindow.StateChanged += delegate {
                if (MainWindow.WindowState == WindowState.Minimized) MainWindow.Hide();
            };
            Find<Button>("Minimize").Click += delegate { MainWindow.Hide(); };
            if (verify)
            {
                MainWindow.WindowStartupLocation = WindowStartupLocation.Manual;
                MainWindow.Left = -15000;
                MainWindow.Top = -15000;
                MainWindow.ShowActivated = MainWindow.ShowInTaskbar = false;
            }
            else
            {
                menu = new Forms.ContextMenuStrip();
                menu.Items.Add("打开窗口", null, delegate { Restore(); });
                menu.Items.Add("复制常用代理地址", null, delegate {
                    var pool = state == null ? null : state.pools.FirstOrDefault(p => p.enabled && !p.stale);
                    if (pool != null) Copy(pool);
                    else { Restore(); Notice("请先创建并启用代理池。"); }
                });
                menu.Items.Add("设备接入", null, delegate { Restore(); Navigate(3); });
                menu.Items.Add(new Forms.ToolStripSeparator());
                menu.Items.Add("退出", null, delegate { Quit(); });
                tray = new Forms.NotifyIcon {
                    Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location),
                    ContextMenuStrip = menu, Visible = true, Text = "Proxy Port Manager"
                };
                tray.DoubleClick += delegate { Restore(); };
#if M7
                tray.BalloonTipClicked += delegate { if(pendingPins.Count>0) Restore(); };
                MainWindow.Activated += delegate { Dispatcher.BeginInvoke(new Action(ShowPendingPin)); };
#endif
                timer.Tick += delegate { Poll(); };
                timer.Start();
                SystemEvents.PowerModeChanged += PowerChanged;
            }
            MainWindow.Show();
            Start();
        }

        void Restore()
        {
            if (closed || verify) return;
            MainWindow.Show();
            if (MainWindow.WindowState == WindowState.Minimized) MainWindow.WindowState = WindowState.Normal;
            MainWindow.Activate();
        }

        void PowerChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume) Dispatcher.BeginInvoke(new Action(() => { resumeDue = true; Poll(); }));
        }

        async void Poll()
        {
            if (busy || modal || quitting || state == null || !MainWindow.IsEnabled || choosingPool) return;
#if !M2
            var due = state.subscriptions.FirstOrDefault(s => s.remote && s.enabled && s.due > 0 &&
                s.due <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            if (!resumeDue && due != null && !verify)
            {
                await Send(new { action = "refreshSubscription", due.id });
                return;
            }
#endif
#if M7
            if(scanningDevices)return;
            PollEntryPins();
            if(busy || modal || quitting)return;
            bool refresh=MainWindow.IsVisible && RefreshDue();
#endif
            if (resumeDue || state.bindings > 0 || (page == 3 && MainWindow.IsVisible))
            {
                string action = resumeDue ? "resume" : "scan";
                resumeDue = false;
#if M7
                if(action=="scan" && page==3 && MainWindow.IsVisible)await RefreshDevices();
                else
#endif
                await Send(new { action }, true);
            }
#if M2
#if M7
            else if (refresh && page!=8 && page!=10)
#else
            else if (MainWindow.IsVisible && (page <= 2 || page == 4))
#endif
                await Send(new { action = "snapshot" }, true);
#if M6
#if M7
            if(state!=null && (page==8 || page==10) && MainWindow.IsVisible && (RunningCheck || refresh) &&
                !(System.Windows.Input.Keyboard.FocusedElement is TextBox))RefreshHealth();
#else
            if(page==8 && MainWindow.IsVisible && health!=null && (bool)health["running"])RefreshHealth();
#endif
#endif
#endif
        }

        void Notice(string text, bool error = false)
        {
            var panel = Find<TextBlock>("Notice");
            panel.Foreground = Ink(error ? "#B73925" : "#506781");
            panel.Text = text;
#if M7
            Find<Border>("Toast").Visibility=Visibility.Visible;toastTimer.Stop();toastTimer.Start();
#endif
        }

        void Working(bool value, bool silent = false)
        {
            busy = value;
            Find<ProgressBar>("Progress").Visibility = value ? Visibility.Visible : Visibility.Hidden;
            nav.IsEnabled = body.IsEnabled = toolbar.IsEnabled = !value;
            if (value && !silent) Notice("正在处理，请稍候…");
        }

        async void Start()
        {
            if (busy || quitting) return;
            Working(true);
            Notice("正在启动本机内核…");
            try
            {
                Directory.CreateDirectory(directory);
                if (profileLock == null)
                    profileLock = new FileStream(Path.Combine(directory,"profile.lock"), FileMode.OpenOrCreate,
                        FileAccess.ReadWrite, FileShare.None);
                session = new Session(root);
#if M7
                session.ConsentChanged=wait=>Dispatcher.BeginInvoke(new Action(()=>ShowConsent(wait)));
#endif
                session.Failed += Fail;
                state = await session.StartAsync(directory, verify);
                Working(false);
                Render();
                Notice(state.bindings == 0 ? "桌面版独立运行   ·   仅本机可访问   ·   端口 " + Range : "有设备等待恢复，请查看设备接入。");
            }
            catch (Exception ex) { Fail(ex.Message); }
            if (verify) VerifyLoop();
            else if (quitting) Finish();
            else if (page == 3 && state != null) Poll();
        }

        void Fail(string error)
        {
            if (session != null) session.Dispose();
            session = null;
            state = null;
            Working(false);
            Find<TextBlock>("Engine").Text = "●  内核已停止";
            Find<TextBlock>("Engine").Foreground = Ink("#B73925");
            if (tray != null) tray.Text = "Proxy Port Manager · 已停止";
            body.Children.Clear();
            toolbar.Children.Clear();
            nav.Children.Clear();
            body.Children.Add(Card(Column(Title("桌面内核不可用"), Detail(error), Btn("重新启动", Start, true))));
#if M3
            ReleaseControls();
#endif
            Notice(error, true);
        }

        async Task Send(object command, bool silent = false)
        {
            if (busy || quitting || state == null) return;
            Working(true, silent);
            try
            {
                var old = state;
                state = await session.CallAsync(command);
                Working(false);
                if (!silent || page == 3 || RefreshRequired(old) || (page == 0 && (old.bindings != state.bindings ||
                    old.devices.Count(d => d.state == "connected") != state.devices.Count(d => d.state == "connected")))) Render();
                if (!String.IsNullOrEmpty(state.error)) Notice(state.error, true);
                else if (!silent) Notice(String.IsNullOrEmpty(state.message) ? "已刷新" : state.message);
            }
            catch (Exception ex) { Fail(ex.Message); }
            if (quitting) Finish();
        }

        async void Quit()
        {
            if (quitting || closed || modal) return;
            if (!busy && state != null && state.api && !verify)
            {
                modal = true;
                try { await Send(new { action = "snapshot" },true); }
                finally { modal = false; }
            }
            if ((state != null && (state.bindings > 0 || state.pools.Any(p => !String.IsNullOrEmpty(p.session)))) || busy)
            {
                Restore();
                modal = true;
                var choice = MessageBox.Show(MainWindow,
                    "退出会等待当前操作完成、断开设备、结束代理会话并停止代理。外部浏览器不会关闭。\n\n选择“是”退出，选择“否”最小化到托盘。",
                    "退出 Proxy Port Manager", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
                modal = false;
                if (choice == MessageBoxResult.No) MainWindow.Hide();
                if (choice != MessageBoxResult.Yes)
                {
#if M3
                    maintenance = null;
#endif
                    return;
                }
            }
            quitting = true;
#if M7
            if(consent!=null)consent.Cancel();
            StopUpdates();
#endif
            timer.Stop();
            Notice("正在等待当前操作完成并恢复设备…");
            if (!busy) Finish();
        }

        async void Finish()
        {
            Working(true);
            Notice("正在恢复设备并停止代理…");
            if (session != null)
            {
                try
                {
                    var result = await session.CallAsync(new { action = "stop" });
                    if (result.pending > 0 && !verify)
                    {
#if M3
                        maintenance = null;
#endif
                        MessageBox.Show(MainWindow, "有 " + result.pending + " 台设备尚未恢复。请在设备上线后重新打开桌面版。", "等待恢复");
                    }
                }
                catch (Exception ex)
                {
#if M3
                    maintenance = null;
#endif
                    if (!verify) MessageBox.Show(MainWindow, ex.Message, "退出未完成");
                }
            }
            closed = true;
            Shutdown();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            timer.Stop();
            if (!verify) SystemEvents.PowerModeChanged -= PowerChanged;
            if (tray != null) { tray.Visible = false; tray.Dispose(); menu.Dispose(); }
            if (session != null) session.Dispose();
            if (profileLock != null) profileLock.Dispose();
#if M3
            RunMaintenance();
#endif
            base.OnExit(e);
        }
    }
}
