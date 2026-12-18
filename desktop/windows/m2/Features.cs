using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ProxyPortManager
{
#pragma warning disable 0649
    internal class Team
    {
        public string workspaceId, projectId, workspaceName, projectName;
        public override string ToString() { return workspaceName + (String.IsNullOrEmpty(projectName) ? "" : " · " + projectName); }
    }
    internal class BrowserWindow
    {
        public string workspaceId, dirId, windowName;
        public override string ToString() { return windowName; }
    }
    internal class Token
    {
        public string id, name;
        public long expiresAt;
#if M7
        public long lastUsedAt,revokedAt;
#endif
        public string[] scopes;
    }
    internal class Check { public string name, status; }
    internal class Source
    {
        public string id, name;
        public bool enabled;
    }
    internal class Target
    {
        public string id, name, observations;
        public bool bound;
        public override string ToString() { return name + (bound ? "   ·   已绑定" : "") + "    " + observations; }
    }
    internal class Entry
    {
        public string id, state, speed, issue, script, revision;
        public bool enabled;
        public string[] extra;
        public Target[] nodes;
    }
    internal partial class Snapshot
    {
        public bool login, configured, scheduled;
        public string apiError, once, report, theme;
        public int apiPort, interval;
        public Token[] tokens;
        public Source[] entries;
        public Entry entry;
        public Team[] workspaces;
        public BrowserWindow[] windows;
        public Check[] checks;
    }
#pragma warning restore 0649

    internal sealed partial class DesktopApp
    {
#if M6
        static readonly string[] Pages = { "首页", "我的代理", "订阅与节点", "设备接入", "浏览器与会话", "入口观察", "设置与自动化", "诊断与迁移", "健康监控", "操作记录" };
        static readonly string[] Icons = { "\uE80F", "\uE839", "\uE8F1", "\uE8EA", "\uE774", "\uE9D9", "\uE713", "\uE9CE", "\uE9D2", "\uE81C" };
#else
        static readonly string[] Pages = { "首页", "我的代理", "订阅与节点", "设备接入", "浏览器与会话", "入口观察", "设置与自动化", "诊断与迁移" };
        static readonly string[] Icons = { "\uE80F", "\uE839", "\uE8F1", "\uE8EA", "\uE774", "\uE9D9", "\uE713", "\uE9CE" };
#endif
        static readonly string[] Strategies = { "select", "fallback", "url-test", "consistent-hashing", "round-robin", "session-round-robin" };
        static readonly string[] Labels = { "固定节点", "主备切换", "自动优选", "稳定均衡", "按连接轮询", "会话轮换" };
        string teamKey;
        int sessionPort;
        bool RefreshRequired(Snapshot old)
        {
#if M6
            if(page==2)return !state.subscriptions.Select(s=>new {s.id,s.enabled,s.name,s.updated,s.failed,s.priority,s.intervalSeconds})
                .SequenceEqual(old.subscriptions.Select(s=>new {s.id,s.enabled,s.name,s.updated,s.failed,s.priority,s.intervalSeconds}));
#else
            if (page == 2)
                return !state.subscriptions.Select(s => new { s.id,s.enabled,s.name,s.updated,s.failed })
                    .SequenceEqual(old.subscriptions.Select(s => new { s.id,s.enabled,s.name,s.updated,s.failed }));
#endif
            if (page != 0 && page != 1 && page != 4) return false;
            Func<Pool,string> key = p => p.port + "/" + p.enabled + "/" + p.sessionId + "/" + p.session +
#if M6
#if M7
                "/" + p.activeId + "/" + p.probeState + "/" + p.probe +
#endif
                "/" + p.alias + "/" + p.optionsJson + "/" + p.stale +
#endif
                "/" + p.browserState + "/" + p.strategy + "/" + p.name + "/" + p.protocol + "/" + String.Join(",",p.ids);
            return !state.pools.Select(key).SequenceEqual(old.pools.Select(key)) || old.nodes.Length != state.nodes.Length;
        }

        FrameworkElement SessionRow(Pool pool)
        {
            bool active = !String.IsNullOrEmpty(pool.session);
            string label = !active ? "空闲，开始会话后才会转发" :
                pool.session == "active" ? "使用中    ·    " + pool.sessionNode : "上次会话未完成，请先结束";
            if (pool.browserState == "attention") label += "    ·    无法读取浏览器状态";
            var button = Btn(active ? "结束会话" : "开始会话", async () => {
                if (active && !Confirm("结束当前会话后，此端口将拒绝转发，已打开的浏览器仍会保留。")) return;
                await Send(new { action = active ? "end" : "begin", pool.port, id = pool.sessionId });
            });
            button.IsEnabled = active || (pool.enabled && !pool.stale);
            return HeadingRow(Row(Text(label,13,active ? Green : Slate),button));
        }

        void Browsers()
        {
#if !M7
            toolbar.Children.Add(Btn("刷新状态", async () => await Send(new { action = "snapshot" })));
#endif
            body.Children.Add(Card(Row(Column(Title("Roxy 浏览器"), Detail(state.configured ?
                "已保存本机连接设置    ·    127.0.0.1:" + state.apiPort : "在 Roxy 中开启本地 API，再配置端口和密钥。")),
                Btn(state.configured ? "连接设置" : "连接 Roxy", ConfigureBrowser, !state.configured))));
            var pools = state.pools.Where(p => p.strategy == "session-round-robin").ToArray();
            if (pools.Length == 0)
            {
                body.Children.Add(Card(Column(Title("先创建会话轮换代理池"),
                    Detail("选择至少两个节点。每次会话固定使用一个可用节点，下次开始时轮换。"),
                    Btn("管理代理池  →", () => Navigate(1)))));
                return;
            }
            body.Children.Add(Heading("代理会话"));
            foreach (var item in pools)
            {
                var p = item;
                bool bound = !String.IsNullOrEmpty(p.browser);
                var buttons = new List<FrameworkElement>();
                if (bound)
                {
                    buttons.Add(Btn("解除绑定", async () => {
                        if (Confirm("解除绑定会保留 Roxy 窗口里现有的代理设置。确定解除？"))
                            await Send(new { action = "unbind", p.port });
                    }));
                    var launch = Btn("启动窗口", async () => {
                        if (Confirm("按绑定设置启动“" + p.browser + "”，关闭窗口后会自动结束代理会话。"))
                            await Send(new { action = "openBrowser", p.port });
                    },true);
                    launch.IsEnabled = String.IsNullOrEmpty(p.session) && p.enabled && !p.stale;
                    buttons.Add(launch);
                }
                else if (state.configured && p.enabled)
                {
                    buttons.Add(Btn("绑定窗口", async () => {
                        sessionPort = p.port;
                        await Send(new { action = "teams" });
                    }));
                }
                body.Children.Add(Card(Column(Row(Title(p.Address + "     ·     " + (bound ? p.browser : "未绑定窗口")),
                    buttons.ToArray()),SessionRow(p))));
                if (!bound && state.configured && sessionPort == p.port) BindWindow(p);
            }
        }

        async void ConfigureBrowser()
        {
            var port = new TextBox { Text = state.apiPort.ToString() };
            var key = new PasswordBox { Padding = new Thickness(9), MaxLength = 4096 };
            int number = 0;
            var fields = Column(Detail("本机 Roxy API 端口"),port,Detail("API Key" + (state.configured ? "，端口不变时可留空" : "")),key);
            if (!Form("连接 Roxy",fields,() => !Int32.TryParse(port.Text,out number) || number < 1 || number > 65535 ?
                "请输入有效端口" : ((!state.configured || number != state.apiPort) && key.Password.Length == 0 ? "请填写 API Key" : ""))) return;
            await Send(new { action = "roxyConnect", apiPort = number, apiKey = key.Password });
            key.Clear();
        }

        void BindWindow(Pool p)
        {
            var teams = new ComboBox { ItemsSource = state.workspaces, SelectedItem =
                state.workspaces.FirstOrDefault(t => t.workspaceId + "/" + t.projectId == teamKey) ?? state.workspaces.FirstOrDefault() };
            var windows = new ComboBox { ItemsSource = state.windows, SelectedIndex = 0 };
            var sync = new CheckBox { Content = "启动时将此地址写入 Roxy 窗口的代理设置", Margin = new Thickness(0,14,0,8) };
            teams.SelectionChanged += delegate { windows.ItemsSource = null; };
            body.Children.Add(Card(Column(Title("绑定到端口 " + p.port),Detail("团队与项目"),
                Row(teams,Btn("读取窗口",async () => {
                    var t = teams.SelectedItem as Team;
                    if (t == null) return;
                    teamKey = t.workspaceId + "/" + t.projectId;
                    await Send(new { action = "windows",t.workspaceId,t.projectId });
                })),Detail("浏览器窗口"),windows,sync,
                Row(Detail("未勾选时，请自行确认该窗口已使用此代理地址。"),Btn("确认绑定",async () => {
                    var w = windows.SelectedItem as BrowserWindow;
                    if (w == null) { Notice("请先读取并选择窗口。",true); return; }
                    await Send(new { action = "bind",p.port,id = w.dirId,w.workspaceId,syncProxy = sync.IsChecked == true });
                },true)))));
        }

        void Entries()
        {
            body.Children.Add(Detail("观察自由猫客户端的入口变化。只记录候选和验证结果，不自动切换现有代理。"));
            if (state.entries.Length == 0)
                body.Children.Add(Card(Column(Title("未找到支持入口观察的在线订阅"),
                    Detail("添加匹配的自由猫订阅后，选择已绑定的节点或额外观察目标。"),
                    Btn("管理订阅  →", () => Navigate(2)))));
            foreach (var source in state.entries)
            {
                var sub = source;
                body.Children.Add(Card(Row(Column(Title(sub.name),Detail(sub.enabled ? "已启用观察" : "观察已关闭")),
                    Btn("查看与配置",async () => await Send(new { action = "entry",sub.id })))));
                var e = state.entry;
                if (e == null || e.id != sub.id) continue;
#if M6
                body.Children.Add(Btn("候选记录与复验",()=>CandidateDialog(sub.id)));
#endif
                var speed = new ComboBox { ItemsSource = new[] { "均衡", "快速", "低频" },
                    SelectedIndex = e.speed == "quiet" ? 2 : e.speed == "fast" ? 1 : 0 };
                var targets = new ListBox { Height = 160, ItemsSource = e.nodes, SelectionMode = SelectionMode.Multiple };
                foreach (var target in e.nodes.Where(n => e.extra.Contains(n.id))) targets.SelectedItems.Add(target);
                var enable = new CheckBox { Content = "启用入口观察", IsChecked = e.enabled, VerticalAlignment = VerticalAlignment.Center };
                var status = new Dictionary<string,string> {
                    {"missing","未找到本机客户端"}, {"unmatched","客户端未选中此订阅"}, {"install","请将观察脚本应用到对应客户端配置"},
                    {"outdated","请更新客户端中的观察脚本"}, {"conflict","已有其他脚本，请先检查客户端设置"},
                    {"watching","正在观察"}, {"disabled","订阅已停用"}, {"cacheError","本地记录不可读"}, {"plan","请检查观察范围"}
                };
                string label;
                if (!status.TryGetValue(e.state ?? "",out label)) label = "暂时无法采样，请检查客户端与网络";
                var script = Btn("复制观察脚本",() => {
                    try { Clipboard.SetText(e.script); Notice("已复制脚本，请在匹配的客户端配置中手动应用。"); }
                    catch { Notice("剪贴板忙，请重试。",true); }
                });
                script.IsEnabled = !String.IsNullOrEmpty(e.script);
                body.Children.Add(Card(Column(Title(label),Detail(e.issue ?? ""),
                    Row(enable,speed), Detail("已绑定节点自动纳入。单击选择额外节点，最多共 24 个。更改后请先保存，再复制脚本。"),
                    targets,HeadingRow(Row(Detail(e.revision ?? ""),script,
                        Btn("刷新观察",async () => await Send(new { action = "sample", e.id })),
                        Btn("保存",async () => await Send(new { action = "saveEntry",e.id, enabled = enable.IsChecked == true,
                            speed = new[] { "balanced","fast","quiet" }[speed.SelectedIndex],
                            extra = targets.SelectedItems.Cast<Target>().Select(n => n.id).ToArray() }),true))))));
            }
        }
    }
}
