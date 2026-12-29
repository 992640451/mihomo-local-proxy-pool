using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        bool modal;

        const string ReleaseNotice="将自动断开受影响的设备、结束关联的浏览器会话并解绑，浏览器窗口会保留。离线设备上线后继续恢复原设置。";

        bool ConfirmPoolRemoval(int port)
        {
            return Confirm("删除端口 "+port+" 的代理池？\n\n"+ReleaseNotice);
        }

        bool ConfirmSubscriptionRemoval(Subscription sub)
        {
            return Confirm("删除订阅“"+sub.name+"”及其全部节点？\n\n"+
                "将从所有代理池移除这些节点，删除清空的代理池并释放端口。其他订阅的节点会保留。\n"+
                "只剩一个节点的代理池将改为固定使用该节点，会话轮换池还会停用。\n\n"+ReleaseNotice);
        }

        bool Confirm(string question)
        {
            modal = true;
            try { return MessageBox.Show(MainWindow, question, "Proxy Port Manager", MessageBoxButton.OKCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel) == MessageBoxResult.OK; }
            finally { modal = false; }
        }

        bool Form(string heading, StackPanel fields, Func<string> validate,string buttonText="保存")
        {
            var dialog = new Window {
                Owner = MainWindow, Title = heading, FontFamily = MainWindow.FontFamily, FontSize = 14,
                Width = 570, SizeToContent = SizeToContent.Height, MaxHeight = SystemParameters.WorkArea.Height - 20,
                ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            var warning = Detail("");
            warning.Foreground = Ink("#B73925");
            var save = Btn(buttonText, () => {
                warning.Text = validate();
                if (String.IsNullOrEmpty(warning.Text)) dialog.DialogResult = true;
            }, true);
            var cancel = Btn("取消", () => dialog.DialogResult = false);
            cancel.IsCancel = true;
            var buttons = Row(warning,cancel,save);
#if M2
            ApplyTheme(dialog);
#endif
#if M7
            if(heading=="新建代理" || heading=="修改代理"){
                dialog.SizeToContent=SizeToContent.Manual;
                dialog.WindowStyle=WindowStyle.None;
                dialog.Height=Math.Min(MainWindow.ActualHeight-36,SystemParameters.WorkArea.Height-36);
                dialog.WindowStartupLocation=WindowStartupLocation.Manual;
                var origin=MainWindow.PointToScreen(new Point(MainWindow.ActualWidth-dialog.Width-16,0));
                var position=PresentationSource.FromVisual(MainWindow).CompositionTarget.TransformFromDevice.Transform(origin);
                dialog.Left=position.X;dialog.Top=position.Y;
                var panel=new DockPanel();
                var head=Row(Title(heading),ActionButton("","X",()=>dialog.DialogResult=false,false,true));
                DockPanel.SetDock(head,Dock.Top);panel.Children.Add(head);
                var foot=Pad(buttons,0,12,true);DockPanel.SetDock(foot,Dock.Bottom);panel.Children.Add(foot);
                panel.Children.Add(new ScrollViewer{Content=fields,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
                dialog.Content=new Border{Child=panel,Padding=new Thickness(24),Background=Ink("#FFFFFF")};
            }
            else
#endif
            {
                var content=Column(Title(heading),fields,buttons);
                content.Margin=new Thickness(24);
                dialog.Content=new ScrollViewer{Content=content,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            }
            if (verify) VerifyDialog(dialog, fields, save);
            modal = true;
            try { return dialog.ShowDialog() == true; }
            finally { modal = false; }
        }

#if !M6
        async void EditSource(Subscription existing)
        {
            var name = new TextBox { Text = existing == null ? "" : existing.name, MaxLength = 100 };
            var fields = Column(Detail("订阅名称"), name);
            var source = new TextBox { AcceptsReturn = true, Height = 190, VerticalContentAlignment = VerticalAlignment.Top,
                TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsUndoEnabled = false };
            if (existing == null)
            {
                fields.Children.Add(Detail("订阅地址或 Clash YAML 内容"));
                fields.Children.Add(source);
                fields.Children.Add(Detail("只导入可信来源。链接和节点信息保存在当前 Windows 用户的数据目录中。"));
            }
            if (!Form(existing == null ? "添加订阅" : "修改订阅名称", fields, () =>
                String.IsNullOrWhiteSpace(name.Text) ? "请输入名称" :
                existing == null && String.IsNullOrWhiteSpace(source.Text) ? "请填写地址或 YAML" : "")) return;
            await Send(new { action = existing == null ? "import" : "renameSubscription",
                id = existing == null ? "" : existing.id, name = name.Text.Trim(), source = source.Text });
        }

#endif
        async void EditPool(Pool existing)
        {
            var used = new HashSet<int>(state.pools.Select(p => p.port));
            int port = existing == null ? Enumerable.Range(FirstPort,100).FirstOrDefault(p => !used.Contains(p)) : existing.port;
            if (port == 0) { Notice("桌面端口已用完。",true); return; }
            var number = new TextBox { Text = port.ToString(), IsReadOnly = existing != null };
            var protocol = new ComboBox { ItemsSource = new[] { "Mixed", "HTTP", "SOCKS5" }, Width = 120,
                SelectedItem = existing == null ? "Mixed" : existing.protocol };
            var strategy = new ComboBox { ItemsSource = Labels, Width = 166,
                SelectedIndex = existing == null ? 0 : Array.IndexOf(Strategies,existing.strategy) };
            var enabled = new CheckBox { Content = "启用此代理池", IsChecked = existing == null || existing.enabled,
                Margin = new Thickness(0,13,0,16) };
            var selected = new List<Node>();
            if (existing != null)
                foreach (string id in existing.ids)
                {
                    var node = state.nodes.FirstOrDefault(n => n.id == id);
                    if (node != null) selected.Add(node);
                }
#if M7
            var fields=Column(Detail("本机端口 "+Range+"、协议和策略"),Row(number,protocol,strategy),NodePicker(selected,strategy),enabled);
#else
            var filter = new TextBox();
            var results = new ListBox { Height = 128, Margin = new Thickness(0,6,0,0) };
            var chosen = new ListBox { Height = 94 };
            var counter = Detail("");
            Action update = () => {
                chosen.ItemsSource = selected.ToArray();
                counter.Text = "已选 " + selected.Count + " 个节点，按添加顺序使用";
            };
            Action searchNodes = () => { results.ItemsSource = Matches(filter.Text).ToArray(); };
            Action add = () => {
                var n = results.SelectedItem as Node;
                if (n == null) return;
                if (strategy.SelectedIndex == 0) selected.Clear();
                if (!selected.Contains(n)) selected.Add(n);
                update();
            };
            filter.TextChanged += delegate { searchNodes(); };
            results.MouseDoubleClick += delegate { add(); };
            strategy.SelectionChanged += delegate {
                if (strategy.SelectedIndex == 0 && selected.Count > 1)
                    selected.RemoveRange(1,selected.Count - 1);
                update();
            };
            update();
            searchNodes();
            var fields = Column(Detail("本机端口 " + Range + "、协议和策略"), Row(number,protocol,strategy),
                Detail("搜索节点或订阅，双击添加。固定节点模式下会替换原节点。"),
                Row(filter,Btn("添加所选",add)),results,Row(counter,Btn("移除所选", () => {
                    selected.Remove(chosen.SelectedItem as Node); update();
                })),chosen, enabled);
#endif
#if M6
            int missing=existing==null?0:existing.ids.Length-selected.Count;
            if(missing>0) fields.Children.Add(Detail("有 "+missing+" 个失效节点未列入，保存将移除它们。"));
            var advanced=new StrategyFields(fields,existing);
#endif
#if M7
            if (!Form(existing==null?"新建代理":"修改代理",fields,()=>{
#else
            if (!Form(existing == null ? "新建代理池" : "编辑代理池", fields, () => {
#endif
#if M6
                string warning=advanced.Validate();
                if(warning!="")return warning;
#endif
                if (!Int32.TryParse(number.Text,out port) || port < FirstPort || port >= FirstPort + 100) return "端口应在 " + Range + " 之间";
                if (existing == null && used.Contains(port)) return "端口已使用";
                if (selected.Count == 0) return "请添加节点";
                if (selected.Count > 64) return "最多选择 64 个节点";
                if (strategy.SelectedIndex != 0 && selected.Count < 2) return "此策略至少需要两个节点";
                return "";
            })) return;
#if M6
            if(missing>0 && !Confirm("确认移除 "+missing+" 个失效节点并保存？"))return;
#endif
            await Send(new { action = "savePool", port, ids = selected.Select(n => n.id).ToArray(),
#if M6
                alias=advanced.alias.Text,strategyOptions=advanced.options,
#endif
                protocol = protocol.SelectedItem, strategy = Strategies[strategy.SelectedIndex],
                enabled = enabled.IsChecked == true, edit = existing != null });
        }
    }
}
