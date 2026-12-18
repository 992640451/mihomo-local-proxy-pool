using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        readonly DispatcherTimer updateTimer = new DispatcherTimer { Interval = TimeSpan.FromHours(6) };
        readonly Popup updatePanel = new Popup { StaysOpen = false, Placement = PlacementMode.Top, AllowsTransparency = true };
        static readonly string UpdateFolder = Path.Combine(Layout.Data, "updates");
        static readonly string UpdateSettings = Path.Combine(UpdateFolder, "settings.json");
        CancellationTokenSource updateJob;
        DesktopUpdate latest;
        DateTime lastChecked;
        string currentRelease, readyFile, updateError;
        bool autoDownload, downloading;
        int downloadPercent;
        Action refreshPanel;

        void InitializeUpdates()
        {
            var button = Find<Button>("VersionButton");
            button.Click += delegate { ShowUpdates(); };
            button.ToolTip = "应用更新";
            updatePanel.PlacementTarget = button;
            updatePanel.VerticalOffset = -6;
            updatePanel.Closed += delegate { refreshPanel = null; };
            MainWindow.Deactivated += delegate { updatePanel.IsOpen = false; };
            var versionPath = Path.Combine(root, "desktop-version.txt");
            currentRelease = verify && !File.Exists(versionPath) ? "0.0.0" : File.ReadAllText(versionPath).Trim();
            if (verify) return;
            try
            {
                Layout.Ensure(UpdateFolder);
                autoDownload = (bool?)Files.Read(UpdateSettings)["autoDownload"] ?? false;
                foreach (string path in Directory.GetFiles(UpdateFolder))
                {
                    string name = Path.GetFileName(path);
                    Guid partial;
                    if (name.EndsWith(".part") && Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out partial))
                        File.Delete(path);
                    const string prefix = "ProxyPortManager-";
                    Version old;
                    if (name.StartsWith(prefix) && name.EndsWith(".ppm") &&
                        Version.TryParse(Path.GetFileNameWithoutExtension(path).Substring(prefix.Length),out old)
                        && old <= Package.Parse(currentRelease)) File.Delete(path);
                }
            }
            catch (Exception) { /* A read-only cache must not block startup or manual checks. */ }
            updateTimer.Tick += delegate { CheckUpdates(); };
            updateTimer.Start();
            MainWindow.Loaded += delegate { CheckUpdates(); };
        }

        void StopUpdates()
        {
            updateTimer.Stop();
            updatePanel.IsOpen = false;
            if (updateJob != null) updateJob.Cancel();
        }

        bool HasUpdate { get { return latest != null && latest.Digest != null; } }

        void UpdateStatus()
        {
            if (quitting || closed) return;
            var badge = Find<TextBlock>("UpdateBadge");
            badge.Text = readyFile != null ? "待重启" : HasUpdate ? "新版" : "•••";
            badge.Foreground = Ink(HasUpdate ? Orange : Slate);
            if (refreshPanel != null) refreshPanel();
        }

        async void CheckUpdates()
        {
            if (updateJob != null || quitting || verify) return;
            var job = updateJob = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            updateError = null;
            UpdateStatus();
            bool fetch = false;
            try
            {
                var result = await Task.Run(() => DesktopUpdate.Check(currentRelease,job.Token));
                if (quitting) return;
                if (latest == null || latest.Version != result.Version || latest.Digest != result.Digest) readyFile = null;
                latest = result;
                lastChecked = DateTime.Now;
                fetch = HasUpdate && readyFile == null && (autoDownload || File.Exists(Path.Combine(UpdateFolder,latest.FileName)));
            }
            catch (InvalidDataException e) { updateError = e.Message; }
            catch (Exception) { updateError = "无法检查更新，请检查网络后重试。"; }
            finally
            {
                updateJob = null;
                job.Dispose();
                UpdateStatus();
            }
            if (fetch) DownloadUpdate(autoDownload);
        }

        async void DownloadUpdate(bool allowDownload = true)
        {
            if (updateJob != null || !HasUpdate || quitting || verify) return;
            var job = updateJob = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            var release = latest;
            updateError = null;
            downloading = true;
            downloadPercent = -1;
            UpdateStatus();
            try
            {
                IProgress<int> progress = new Progress<int>(value => {
                    if (job == updateJob) { downloadPercent = value; UpdateStatus(); }
                });
                readyFile = await Task.Run(() => release.Stage(UpdateFolder,job.Token,progress.Report,allowDownload));
                if (readyFile != null && !quitting && !updatePanel.IsOpen)
                {
                    string message = "v" + release.Version + " 已就绪，点击左下角版本号重启安装。";
                    if (MainWindow.IsVisible) Notice(message);
                    else if (tray != null) tray.ShowBalloonTip(5000,"应用更新",message,System.Windows.Forms.ToolTipIcon.Info);
                }
            }
            catch (InvalidDataException e) { updateError = e.Message; }
            catch (Exception) { updateError = "更新下载未完成，请检查网络和磁盘空间后重试。"; }
            finally
            {
                downloading = false;
                updateJob = null;
                job.Dispose();
                UpdateStatus();
            }
        }

        void ShowUpdates()
        {
            if (quitting || modal) return;
            updatePanel.Child = BuildUpdatePanel();
            updatePanel.IsOpen = true;
        }

        Border BuildUpdatePanel()
        {
            var link = Flat(Text("GitHub Releases ↗",12,Slate),() => {
                updatePanel.IsOpen = false;
                try { Process.Start(new ProcessStartInfo(DesktopUpdate.Releases + "/latest") { UseShellExecute = true }); }
                catch (Exception) { Notice("无法打开浏览器。", true); }
            });
            var check = Btn("检查更新",CheckUpdates);
            var status = Text("",13,Green,true);
            var checkedAt = Text("",12,Slate);
            var auto = new CheckBox { IsChecked = autoDownload, ToolTip = "自动下载更新", IsEnabled = !verify };
            System.Windows.Automation.AutomationProperties.SetName(auto, "自动下载更新");
            auto.Style = (Style)MainWindow.FindResource("UpdateSwitch");
            auto.Click += delegate {
                try
                {
                    Layout.Ensure(UpdateFolder);
                    Files.Save(UpdateSettings,new { autoDownload = auto.IsChecked == true });
                    autoDownload = auto.IsChecked == true;
                    if (autoDownload && HasUpdate && readyFile == null) DownloadUpdate();
                }
                catch (Exception) { auto.IsChecked = autoDownload; updateError = "无法保存自动下载设置。"; UpdateStatus(); }
            };
            var notes = Detail("");
            notes.TextTrimming = TextTrimming.None;
            var changes = new Expander { Content = new ScrollViewer { Content = notes, MaxHeight = 132,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
            var error = Detail("");
            error.Foreground = Ink("#B73925");
            var progress = new ProgressBar { Height = 5, Maximum = 100, Foreground = Ink("#FF943D"), Margin = new Thickness(0,4,0,10) };
            var action = Btn("", () => {
                if (readyFile == null) { DownloadUpdate(); return; }
                if (busy || modal) { Notice("请等当前操作完成后再更新。"); return; }
                updatePanel.IsOpen = false;
                InstallUpdate(readyFile, latest);
            }, true);
            action.HorizontalAlignment = HorizontalAlignment.Stretch;
            var content = Column(Row(Title("应用更新"),link),
                Pad(Row(Column(Horizontal(Text("v" + currentRelease,16,Navy,true),Pad(status,9,0)),checkedAt),check),0,15),
                Pad(Column(Row(Text("自动下载更新",14,Navy,true),auto),
                    Detail("后台下载并验证更新包，确认后才会重启。")),0,12,true),
                changes,error,progress,action);
            changes.Margin = new Thickness(0,0,0,10);
            var panel = Surface(content,20,16);
            panel.Margin = new Thickness(0);
            panel.Width = 398;
            refreshPanel = delegate {
                bool checking = updateJob != null && !downloading;
                auto.IsEnabled = !downloading && !verify;
                check.IsEnabled = updateJob == null && !verify;
                status.Text = checking ? "正在检查…" : latest == null ? "尚未检查" : HasUpdate ? "发现 v" + latest.Version :
                    latest.Version == currentRelease ? "已是最新" : "高于正式版";
                status.Foreground = Ink(HasUpdate ? Orange : Slate);
                checkedAt.Text = lastChecked == default(DateTime) ? "启动时自动检查" :
                    "上次检查  " + lastChecked.ToString("MM-dd HH:mm");
                changes.Visibility = latest == null ? Visibility.Collapsed : Visibility.Visible;
                if (latest != null)
                {
                    changes.Header = "v" + latest.Version + " 更新内容";
                    notes.Text = String.IsNullOrWhiteSpace(latest.Notes) ? "请前往 GitHub Releases 查看。" : latest.Notes;
                }
                error.Visibility = updateError == null ? Visibility.Collapsed : Visibility.Visible;
                error.Text = updateError;
                progress.Visibility = downloading ? Visibility.Visible : Visibility.Collapsed;
                progress.IsIndeterminate = downloadPercent < 0;
                progress.Value = Math.Max(0,downloadPercent);
                action.Visibility = HasUpdate ? Visibility.Visible : Visibility.Collapsed;
                action.IsEnabled = updateJob == null && !verify;
                action.Content = downloading ? (downloadPercent == 100 ? "正在验证签名…" :
                    downloadPercent < 0 ? "正在准备下载…" : "下载中  " + downloadPercent + "%") :
                    readyFile != null ? "立即更新并重启" : "下载更新";
            };
            refreshPanel();
            return panel;
        }
    }
}
