using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
#if M7
        const string Navy="#192235", Slate="#637087", Orange="#AC4706", Green="#087854";
#else
        const string Navy = "#192B43", Slate = "#62758B", Orange = "#D9540C", Green = "#087960";
#endif
#if !M2
        bool RefreshRequired(Snapshot old) { return false; }
        static readonly string[] Pages = { "首页", "我的代理", "订阅与节点", "设备接入" };
        static readonly string[] Icons = { "\uE80F", "\uE839", "\uE8F1", "\uE8EA" };
        static readonly string[] Strategies = { "select", "fallback", "url-test", "consistent-hashing", "round-robin" };
        static readonly string[] Labels = { "固定节点", "主备切换", "自动优选", "稳定均衡", "按连接轮询" };
#endif
        string search = "";
        bool choosingPool;
        readonly Dictionary<string, int> choices = new Dictionary<string, int>();

#if M7
        static Brush Ink(string value) { return Palette(value); }
#else
        static Brush Ink(string value) { return (Brush)new BrushConverter().ConvertFromString(value); }
#endif

        static IEnumerable<FrameworkElement> Controls(FrameworkElement parent)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
            {
                yield return child;
                foreach (var element in Controls(child)) yield return element;
            }
        }

        static TextBlock Text(string value, double size = 14, string color = Navy, bool strong = false)
        {
            return new TextBlock { Text = value, FontSize = size, Foreground = Ink(color),
                FontWeight = strong ? FontWeights.SemiBold : FontWeights.Normal,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        }

        static TextBlock Title(string value) { return Text(value, 17, Navy, true); }
        static TextBlock Detail(string value)
        {
            var line = Text(value, 13, Slate);
            line.TextWrapping = TextWrapping.Wrap;
            line.Margin = new Thickness(0, 7, 0, 9);
            return line;
        }

        static Button Btn(string title, Action action, bool primary = false)
        {
            var button = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center };
            if (primary)
            {
#if M7
                button.Background=Ink("#FF943D"); button.BorderBrush=Ink("#FA8C32");button.Foreground=Ink("#321B0B");
                button.FontWeight=FontWeights.SemiBold;button.MinHeight=40;button.Padding=new Thickness(18,0,18,0);
#else
                button.Background = button.BorderBrush = Ink("#E55B12");
                button.Foreground = Brushes.White;
#endif
            }
            button.Click += delegate { action(); };
            return button;
        }

        static StackPanel Column(params UIElement[] children)
        {
            var column = new StackPanel();
            foreach (var child in children) column.Children.Add(child);
            return column;
        }

        static DockPanel Row(UIElement left, params FrameworkElement[] right)
        {
            var row = new DockPanel();
            foreach (var child in right.Reverse())
            {
                DockPanel.SetDock(child, Dock.Right);
                child.Margin = new Thickness(8, 0, 0, 0);
                row.Children.Add(child);
            }
            row.Children.Add(left);
            return row;
        }

        static Border Card(UIElement content)
        {
#if M7
            return Surface(content,24,20);
#else
            return new Border { Child = content, CornerRadius = new CornerRadius(12), Background = Brushes.White,
                BorderBrush = Ink("#E1E7F0"), BorderThickness = new Thickness(1), Padding = new Thickness(20,18,20,18),
                Margin = new Thickness(0,0,0,12) };
#endif
        }

        static TextBlock Heading(string label)
        {
            var block = Title(label);
            block.Margin = new Thickness(0,12,0,12);
            return block;
        }

        void Copy(Pool pool)
        {
            CopyText(pool.Address, "已复制 " + pool.Address);
        }

        void Navigate(int target)
        {
            if (state == null || busy || quitting || modal) return;
            page = target;
            Find<ScrollViewer>("Scroll").ScrollToTop();
            Render();
            if (page == 3) Poll();
#if M6
            if(page==8 || page==10) RefreshHealth();
            if(page==9) RefreshAudit();
#endif
        }

        void Render()
        {
#if M7
            RenderWorkspace();
#else
            nav.Children.Clear();
            body.Children.Clear();
            toolbar.Children.Clear();
            for (int index = 0; index < Pages.Length; index++)
            {
                int target = index;
                bool active = target == page;
                var button = Btn("", () => Navigate(target));
                var stack = new StackPanel { Orientation = Orientation.Horizontal };
                var icon = Text(Icons[target], 17, active ? Orange : Slate);
                icon.FontFamily = new FontFamily("Segoe MDL2 Assets");
                icon.Margin = new Thickness(0,0,13,0);
                stack.Children.Add(icon);
                stack.Children.Add(Text(Pages[target], 15, active ? Orange : Navy, active));
                button.Content = stack;
                button.Height = 46;
                button.Margin = new Thickness(0,0,0,6);
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.HorizontalAlignment = HorizontalAlignment.Stretch;
                button.BorderBrush = button.Background = active ? Ink("#FFF0E5") : Brushes.White;
                nav.Children.Add(button);
            }
            int connected = state.devices.Count(d => d.state == "connected");
            if (tray != null) tray.Text = "Proxy Port Manager · 运行中 · " + connected + " 台已接入";
            Find<TextBlock>("Engine").Text = "●  内核运行中";
            Find<TextBlock>("Engine").Foreground = Ink(Green);
            Find<TextBlock>("Version").Text = "Mihomo  " + state.version;
            Find<TextBlock>("Title").Text = Pages[page];
            if (page == 0 || page == 1) Pools(connected);
            if (page == 2) Subscriptions();
            if (page == 3) Devices();
#if M2
            if (page == 4) Browsers();
            if (page == 5) Entries();
            if (page == 6) Settings();
            if (page == 7) Diagnostics();
#if M6
            if (page == 8) HealthPage();
            if (page == 9) AuditPage();
#endif
            ApplyTheme(MainWindow);
#endif
#endif
        }

        Border Metric(string label, string value, string description, int index)
        {
            var number = Text(value, 28, index == 0 ? Green : Navy, true);
            number.Margin = new Thickness(0,6,0,6);
            var box = Card(Column(Text(label,13,Slate), number, Text(description,12,Slate)));
            box.Margin = new Thickness(index == 0 ? 0 : 5,0,index == 2 ? 0 : 5,10);
            return box;
        }

        void Pools(int connected)
        {
            bool empty = state.nodes.Length == 0;
            toolbar.Children.Add(empty ? Btn("＋  添加订阅", () => EditSource(null), true) :
                Btn("＋  新建代理池", () => EditPool(null), true));
            if (page == 0)
            {
                var grid = new UniformGrid { Columns = 3 };
                grid.Children.Add(Metric("代理内核", "运行中", "Mihomo  " + state.version, 0));
                grid.Children.Add(Metric("启用的代理池", state.pools.Count(p => p.enabled).ToString(),
                    state.nodes.Length + " 个可用节点", 1));
                grid.Children.Add(Metric("已接入设备", connected.ToString(), (state.bindings - connected) + " 台等待处理", 2));
                body.Children.Add(grid);
                if (state.bindings > connected)
                    body.Children.Add(Card(Row(Text("有设备离线或等待恢复",14,Orange,true), Btn("查看设备", () => Navigate(3)))));
                body.Children.Add(Heading("本机代理池"));
            }
            if (state.pools.Length == 0)
            {
                var prompt = empty ? "先添加一个订阅" : "创建第一个代理池";
                var hint = empty ? "粘贴订阅地址或 Clash YAML，导入可用节点。桌面版单独保存数据，不会同步 Docker 中的订阅。" :
                    "选择一个或多个节点，为它们分配本机端口。创建后即可复制地址，或在设备接入页连接 MuMu。";
                var go = Btn(empty ? "管理订阅与节点  →" : "选择节点  →", () => { if (empty) Navigate(2); else EditPool(null); });
                body.Children.Add(Card(Column(Title(prompt), Detail(hint), go)));
                return;
            }
#if M6
            foreach (var item in VisiblePools())
#else
            foreach (var item in state.pools.OrderBy(p => p.port))
#endif
            {
                var p = item;
                var status = Text(p.stale ? "节点失效" : p.enabled ? "●  已启用" : "已停用", 13, p.stale ? Orange : p.enabled ? Green : Slate);
                var strategy = Labels[Array.IndexOf(Strategies, p.strategy)];
                var description = p.protocol + "    ·    " + strategy + (p.ids.Length > 1 ? " × " + p.ids.Length : "") + "    ·    " + p.name;
#if M6
                if(!String.IsNullOrEmpty(p.alias)) description=p.alias+"    ·    "+description;
#endif
                var label = Text(description, 13, Slate);
                label.Margin = new Thickness(0,7,0,0);
                label.ToolTip = description;
                var actions = new List<FrameworkElement> { status, Btn("复制地址", () => Copy(p)), Btn("编辑", () => EditPool(p)) };
                if (page == 1)
                {
                    actions.Add(Btn(p.enabled ? "停用" : "启用", async () => await Send(new {
                        action = "savePool", p.port, p.ids, p.strategy, p.protocol, enabled = !p.enabled, edit = true })));
                    actions.Add(Btn("删除", async () => {
                        if (Confirm("删除端口 " + p.port + " 的代理池？")) await Send(new { action = "removePool", p.port });
                    }));
                }
                var line = Column(Row(Column(Title(p.Address),label), actions.ToArray()));
#if M2
#if M6
                if(p.stale) line.Children.Add(HeadingRow(Btn("检查失效节点并修复",()=>RepairDialog(p))));
#endif
                if (p.strategy == "session-round-robin") line.Children.Add(SessionRow(p));
#endif
                if (p.enabled && !p.stale)
                {
                    var probe = Btn("检测出口", async () => await Send(new { action = "probe", p.port }));
                    probe.ToolTip = "经此代理使用 HTTPS 查询 ipwho.is";
                    var result = Row(Text(String.IsNullOrEmpty(p.probe) ? "尚未检测出口" : p.probe, 13, Slate), probe);
                    result.Margin = new Thickness(0,12,0,0);
                    line.Children.Add(result);
                }
                body.Children.Add(Card(line));
            }
        }

        void Subscriptions()
        {
#if M6
            toolbar.Children.Add(Btn("刷新全部",async()=>await Send(new{action="refreshAll"})));
            toolbar.Children.Add(Btn("从客户端导入",ImportClient));
#endif
            toolbar.Children.Add(Btn("＋  添加订阅", () => EditSource(null), true));
            if (state.subscriptions.Length == 0)
                body.Children.Add(Card(Column(Title("还没有订阅"),Detail("支持 HTTP 或 HTTPS 订阅链接，也可以直接粘贴包含 proxies 的 YAML。"))));
            foreach (var item in state.subscriptions)
            {
                var sub = item;
                var buttons = new List<FrameworkElement>();
                if (sub.remote && sub.enabled) buttons.Add(Btn("刷新", async () => await Send(new { action = "refreshSubscription", sub.id })));
#if M6
                buttons.Add(Btn("编辑",()=>EditSource(sub)));
#else
                buttons.Add(Btn("改名", () => EditSource(sub)));
#endif
                buttons.Add(Btn(sub.enabled ? "停用" : "启用", async () => await Send(new {
                    action = "enableSubscription", sub.id, enabled = !sub.enabled })));
                buttons.Add(Btn("删除", async () => {
                    if (Confirm("删除订阅“" + sub.name + "”及其节点？")) await Send(new { action = "removeSubscription", sub.id });
                }));
#if M6
                var info=(sub.remote?"每 "+sub.intervalSeconds+" 秒刷新":"本地 YAML")+" · 优先级 "+sub.priority+" · "+sub.count+" 个节点 · "+
#else
                var info = (sub.remote ? "在线订阅 · 每小时刷新" : "本地 YAML") + "    ·    " + sub.count + " 个节点    ·    " +
#endif
                    (!sub.enabled ? "已停用" : sub.failed ? "刷新失败" : DateTimeOffset.FromUnixTimeMilliseconds(sub.updated).LocalDateTime.ToString("MM-dd HH:mm") + " 更新");
                body.Children.Add(Card(Row(Column(Title(sub.name),Detail(info)),buttons.ToArray())));
            }
            if (state.nodes.Length == 0) return;
            var filter = new TextBox { Text = search, ToolTip = "按名称、协议或订阅搜索", Margin = new Thickness(0,8,0,0) };
            var list = new ListBox { Height = 254, Margin = new Thickness(0,10,0,0) };
            Action update = () => { list.ItemsSource = Matches(filter.Text).Select(n => n.name + "      ·      " + n.type + "      ·      " + n.provider).ToArray(); };
            filter.TextChanged += delegate { search = filter.Text; update(); };
            update();
            body.Children.Add(Heading("可用节点  ·  " + state.nodes.Length));
            body.Children.Add(Card(Column(Row(Detail("搜索节点、协议或订阅"),Btn("新建代理池", () => EditPool(null))),filter,list)));
        }

        IEnumerable<Node> Matches(string filter)
        {
            return state.nodes.Where(n => (n.ToString() + " " + n.type).IndexOf(filter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
        }

        static string DeviceStatus(Device d)
        {
            switch (d.state)
            {
#if M5
                case "vpnBusy":
                    if(d.vpnIssue=="ppm")return "PPM 整机 VPN 正在运行，但本客户端没有绑定记录。若没有其他客户端在使用，请在模拟器的 VPN 设置中断开 PPM Network Lab，再重新接入。";
                    if(d.vpnIssue=="active")return "检测到其他 VPN 连接，请先在原应用中断开，再刷新设备。";
                    return "无法确认 VPN 状态，请在模拟器的网络设置中检查 VPN 后刷新设备。";
                case "waiting": return "模拟器已启动，正在等待 ADB 连接。";
                case "adbDisabled": return "请在 BlueStacks「设置 → 高级」开启本机 Android 调试桥，然后刷新设备。";
                case "unverified": return "无法确认本机 "+d.Platform+" 端口归属，已暂停接入。";
                case "offline": if(d.Genymotion || d.blueInstance!=null)return "实例离线，请在 "+d.Platform+" 启动后刷新。";goto default;
                case "reconnecting": return "整机通道中断，正在等待重连。";
#endif
                case "external": return "正在使用外部代理 " + d.proxy + "，请先在原应用断开。";
                case "available": return "可以接入";
                case "connected": return "已接入本机端口 " + d.port;
                case "unauthorized": return "尚未授权，请在设备上允许 USB 调试。";
                case "ambiguous": return "设备身份不唯一，暂时无法安全接入。";
                case "pending": return "等待恢复原设置，请检查设备连接和 ADB 映射。";
                case "conflict": return "代理设置或映射已变化，请检查后断开。";
                default: return "设备离线，请重新连接。";
            }
        }

        void Devices()
        {
            toolbar.Children.Add(Btn("刷新设备", async () => await Send(new { action = "scan" })));
            body.Children.Add(Heading("MuMu 模拟器与 Android 设备"));
            if (!String.IsNullOrEmpty(state.scanError)) body.Children.Add(Card(Detail(state.scanError)));
            else if (state.devices.Length == 0)
                body.Children.Add(Card(Column(Title("未发现设备"), Detail("请启动 MuMu 并开启 ADB 调试，或通过 USB 连接已授权的 Android 设备。"))));
            var available = state.pools.Where(p => p.enabled && !p.stale && p.protocol != "SOCKS5" && p.strategy != "session-round-robin").ToArray();
            foreach (var device in state.devices)
            {
                var d = device;
                var info = (d.serial ?? "") + (String.IsNullOrEmpty(d.android) ? "" : "    ·    Android " + d.android);
                var content = Column(Title(d.name ?? "Android 设备"), Detail(info),
                    Text(DeviceStatus(d), 14, d.state == "connected" || d.state == "available" ? Green : Orange, true));
#if M5
                DeviceActions(content,d,available);
#else
                if (d.port != 0)
                    content.Children.Add(HeadingRow(Btn("断开并恢复", async () => await Send(new { action = "disconnect", d.id }))));
                else if (d.state == "available")
                {
                    if (available.Length == 0)
                        content.Children.Add(HeadingRow(Btn("请先启用 HTTP 或 Mixed 代理池  →", () => Navigate(1))));
                    else
                    {
                        int chosen;
                        choices.TryGetValue(d.id, out chosen);
                        var pools = new ComboBox { ItemsSource = available, SelectedItem = available.FirstOrDefault(p => p.port == chosen) ?? available[0] };
                        pools.DropDownOpened += delegate { choosingPool = true; };
                        pools.DropDownClosed += delegate { choosingPool = false; };
                        pools.SelectionChanged += delegate { if (pools.SelectedItem != null) choices[d.id] = ((Pool)pools.SelectedItem).port; };
                        content.Children.Add(HeadingRow(Row(pools, Btn("一键接入", async () => {
                            var pool = (Pool)pools.SelectedItem;
                            if (Confirm("将此设备的 Android 系统代理接入 " + pool.Address + "？\n退出时会尝试恢复原设置。"))
                                await Send(new { action = "connect", d.id, pool.port });
                        }, true))));
                    }
                }
#endif
                body.Children.Add(Card(content));
            }
#if M5
            body.Children.Add(Detail("轻量模式只覆盖遵循系统 HTTP 代理的应用。整机模式通过 MuMu 的 Android VPN 转发 TCP、UDP 和 DNS，IPv6 和 UDP 还需节点支持。"));
            body.Children.Add(Detail("整机通道中断时，仍在运行的 VPN 会暂停联网。关闭 VPN 或重启模拟器期间，流量可能直连。"));
#else
            body.Children.Add(Detail("仅接管遵循 Android 系统 HTTP 代理的应用。部分游戏、UDP 和 DNS 可能直连。退出后不再维护连接。"));
#endif
        }

        static FrameworkElement HeadingRow(FrameworkElement element)
        {
            element.Margin = new Thickness(0,16,0,0);
            return element;
        }
    }
}
