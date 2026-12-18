using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        public object Login(string error)
        {
            var username = new TextBox();
            var password = new PasswordBox { Padding = new Thickness(10) };
            var remember = new CheckBox {Content = "此 Windows 用户记住登录 30 天"};
#if M7
            var fields=Column(Detail("使用已迁移的管理账号和密码登录。"),Field("账号",username),HeadingRow(Field("密码",password)),
                HeadingRow(remember),Detail(error));
            if(!Form("代理端口管理",fields,()=>String.IsNullOrWhiteSpace(username.Text) ||
                password.Password.Length==0?"请填写账号和密码":"","登录"))return null;
#else
            var fields = Column(Detail("管理账号"),username,Detail("密码"),password,HeadingRow(remember),Detail(error));
            if (!Form("登录已迁移的账户",fields,() => String.IsNullOrWhiteSpace(username.Text) ||
                password.Password.Length == 0 ? "请填写账号和密码" : "")) return null;
#endif
            return new { action = "login",username = username.Text,password = password.Password,remember = remember.IsChecked == true };
        }

        void Settings()
        {
#if !M7
#if M3
            ReleaseControls();
#endif
#if M6
            body.Children.Add(Card(Column(Row(Title("配置备份"),Btn("加密导出",()=>ExportReport(false)),Btn("预检与恢复",RestoreReport)),
                Detail("包含订阅凭据、节点和代理池。设备、入口记录、访问令牌和历史记录不随备份迁移。"))));
#endif
            if (state.login) body.Children.Add(Card(Row(Title("已登录迁移账号"),
                Btn("取消记住登录",async () => await Send(new { action = "forget" })))));
            var theme = new ComboBox { ItemsSource = new[] {"跟随系统","浅色","深色"},
                SelectedIndex = state.theme == "dark" ? 2 : state.theme == "light" ? 1 : 0, Width = 148 };
            var enabled = new CheckBox { Content = "定时检测代理", VerticalAlignment = VerticalAlignment.Center, IsChecked = state.scheduled };
            var interval = new TextBox { Text = state.interval.ToString(), Width = 88 };
            body.Children.Add(Card(Column(Row(Title("外观与检测"),theme),
                HeadingRow(Row(enabled,Text("间隔",13,Slate),interval,Text("秒",13,Slate))),
                HeadingRow(Row(Detail("仅在桌面应用运行时检测，间隔 300–86400 秒。检测会产生网络流量。"),
                Btn("保存设置",async () => {
                    int seconds;
                    if (!Int32.TryParse(interval.Text,out seconds) || seconds < 300 || seconds > 86400)
                    { Notice("请检查检测间隔。",true); return; }
                    await Send(new { action = "settings", theme = new[] {"system","light","dark"}[theme.SelectedIndex],
                        scheduled = enabled.IsChecked == true, interval = seconds });
                },true))))));
#endif
            var address = "http://127.0.0.1:29780/api/v1";
            body.Children.Add(Card(Column(Row(Title("自动化 API    ·    " + (state.api ? "已启用" : "已关闭")),
                Btn(state.api ? "关闭 API" : "启用 API",async () => await Send(new { action = "api",enabled = !state.api }))),
                Detail(String.IsNullOrEmpty(state.apiError) ? "仅允许本机使用 Bearer 令牌访问，退出应用后停止监听。" : state.apiError),
                new TextBox { Text = address, IsReadOnly = true })));
#if M7
            body.Children.Add(Row(Heading("API 令牌"),Btn("查看 OpenAPI 合同",()=>Details("OpenAPI",Files.Parse(Files.Resource("openapi.json")).ToString())),
                Btn("创建令牌",CreateToken,true)));
#else
            body.Children.Add(Row(Heading("访问令牌"), Btn("创建令牌",CreateToken)));
#endif
            if (state.tokens.Length == 0) body.Children.Add(Detail("尚未创建有效令牌。令牌只在创建成功时显示一次。"));
            foreach (var item in state.tokens)
            {
                var token = item;
#if M7
                string status=token.revokedAt>0?"已撤销":token.expiresAt<=Files.Now?"已过期":"有效";
                var revoke=Btn("撤销",async()=>{
                    if(Confirm("撤销令牌“"+token.name+"”？新请求将失去访问权限。"))await Send(new{action="revoke",token.id});
                });
                revoke.IsEnabled=status=="有效";
                body.Children.Add(Card(Row(Column(Title(token.name),Detail(String.Join(" · ",token.scopes)),
                    Detail("最近使用   "+LocalTime(token.lastUsedAt)+"    到期   "+LocalTime(token.expiresAt))),Pill(status,status=="有效"?Green:Slate),revoke)));
#else
                string expires = DateTimeOffset.FromUnixTimeMilliseconds(token.expiresAt).LocalDateTime.ToString("yyyy-MM-dd");
                body.Children.Add(Card(Row(Column(Title(token.name),Detail(String.Join("  ·  ",token.scopes) + "    " + expires + " 到期")),
                    Btn("撤销",async () => { if (Confirm("撤销令牌“" + token.name + "”？")) await Send(new { action = "revoke",token.id }); }))));
#endif
            }
        }

        async void CreateToken()
        {
            var name = new TextBox { MaxLength = 80 };
            var days = new TextBox { Text = "90" };
            var ports = new CheckBox { Content = "管理代理池、验证和会话" };
            var subs = new CheckBox { Content = "管理订阅" };
            int expires = 0;
            var content = Column(Detail("令牌名称"),name,Detail("有效天数 1–365"),days,
                Detail("默认只读。两项管理权限同时开启时还可导出和恢复包含凭据的配置。"),ports,HeadingRow(subs));
            if (!Form("创建访问令牌",content,() => String.IsNullOrWhiteSpace(name.Text) ? "请填写名称" :
                (!Int32.TryParse(days.Text,out expires) || expires < 1 || expires > 365 ? "请检查天数" : ""))) return;
            var scopes = new List<string>{"read"};
            if (ports.IsChecked == true) scopes.Add("ports:write");
            if (subs.IsChecked == true) scopes.Add("subscriptions:write");
            await Send(new {action = "token",name = name.Text.Trim(),expiresInDays = expires,scopes});
            if (state == null || String.IsNullOrEmpty(state.once)) return;
            var key = new TextBox { IsReadOnly = true, Text = state.once };
            state.once = null;
            var dialog = new Window { Owner = MainWindow, Title = "访问令牌", ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,Width = 570,SizeToContent = SizeToContent.Height };
            var panel = Column(Title("令牌只显示一次"),Detail("请复制并妥善保管。关闭窗口后无法再次查看。"),key,
                HeadingRow(Btn("完成",() => dialog.Close(),true)));
            panel.Margin = new Thickness(24);
            dialog.Content = panel;
            ApplyTheme(dialog);
            modal = true;
            try { dialog.ShowDialog(); } finally { key.Clear(); modal = false; }
        }

        static readonly Dictionary<string,string> CheckNames = new Dictionary<string,string> {
            {"subscriptionDatabase","订阅数据库"},{"sessionDatabase","登录会话"},{"apiTokenDatabase","令牌数据库"},
            {"auditDatabase","操作审计"},{"observationDatabase","检测记录"},{"observationScheduler","检测调度"},
            {"subscriptionScheduler","订阅刷新"},{"mihomoCore","Mihomo 控制接口"},{"catalog","节点与端口配置"},
            {"storage","本机存储"},{"proxySessionStore","代理会话库"},{"roxyStore","浏览器绑定库"},
            {"tokenStore","访问令牌库"},{"observationStore","检测记录库"},{"auditStore","审计库"},
            {"sessionStore","登录会话库"},{"subscriptionStore","订阅库"}
        };

        void Diagnostics()
        {
#if M7
            if(!verify)MigrationPanel();
#endif
#if M6
            toolbar.Children.Add(Btn("导出脱敏报告",()=>ExportReport(true)));
#endif
            toolbar.Children.Add(Btn("运行诊断",async () => await Send(new { action = "diagnose" }),true));
            var copy = Column(Title("Docker 迁移与回退演练"),
                Detail("在线读取本机管理容器的七个数据库和配置副本。只在临时目录中转换端口、重新加密、回退并核对摘要。不会导入当前桌面版或接管设备。"),
                Btn("开始演练",async () => {
                    if (Confirm("将通过本机 Docker 读取数据副本及解密所需信息，临时副本将在演练结束后清理。继续？"))
                        await Send(new { action = "rehearse" });
                }));
            if (!String.IsNullOrEmpty(state.report)) copy.Children.Add(Detail(state.report));
            body.Children.Add(Card(copy));
            body.Children.Add(Heading("本机诊断"));
            if (state.checks.Length == 0)
                body.Children.Add(Card(Detail("检查内核、本机代理端口、调度器、存储和七个数据库。")));
            else
            {
                var rows = Column();
                foreach (var c in state.checks)
                {
                    string label;
                    if (!CheckNames.TryGetValue(c.name,out label)) label = c.name;
                    var row = Row(Text(label),Text(c.status == "ok" ? "通过" : "需检查",13,c.status == "ok" ? Green : Orange));
                    row.Margin = new Thickness(0,6,0,6);
                    rows.Children.Add(row);
                }
                body.Children.Add(Card(rows));
            }
        }

        void ApplyTheme(Window window)
        {
#if M7
            ThemeWindow(window);
#else
            if (state == null) return;
            bool dark = state.theme == "dark";
            if (state.theme == "system")
            {
                object mode = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme",1);
                dark = mode is int && (int)mode == 0;
            }
            var background = Ink(dark ? "#101A29" : "#F5F7FB");
            var surface = dark ? Ink("#1C2A3D") : Brushes.White;
            var border = Ink(dark ? "#32455F" : "#E1E7F0");
            var normal = Ink(dark ? "#EAF0FA" : Navy);
            window.Foreground = normal;
            window.Background = surface;
            var grid = window.Content as Grid;
            if (grid != null) grid.Background = background;
            foreach (var element in Controls(window))
            {
                var card = element as Border;
                if (card != null && card.CornerRadius.TopLeft != 9)
                {
                    card.Background = surface;
                    card.BorderBrush = border;
                }
                var text = element as TextBlock;
                if (text != null && dark)
                {
                    string color = text.Foreground.ToString();
                    if (text == Find<TextBlock>("Engine") || text == Find<TextBlock>("Version")) continue;
                    if (color == "#FF192B43") text.Foreground = normal;
                    if (color == "#FF62758B" || color == "#FF506781") text.Foreground = Ink("#B9C8DA");
                    if (color == "#FF087960") text.Foreground = Ink("#62DCBE");
                    if (color == "#FFD9540C" && !(text.Parent is StackPanel && ((StackPanel)text.Parent).Parent is Button))
                        text.Foreground = Ink("#FFAB75");
                }
                var button = element as Button;
                if (button != null && button.Background.ToString() != "#FFE55B12" && button.Background.ToString() != "#FFFFF0E5")
                {
                    button.Foreground = normal;
                    button.Background = surface;
                    button.BorderBrush = border;
                }
                var check = element as CheckBox;
                if (check != null) check.Foreground = normal;
                if (element is TextBox || element is ListBox || element is PasswordBox)
                {
                    ((Control)element).Background = background;
                    ((Control)element).Foreground = normal;
                    ((Control)element).BorderBrush = border;
                }
            }
#endif
        }
    }
}
