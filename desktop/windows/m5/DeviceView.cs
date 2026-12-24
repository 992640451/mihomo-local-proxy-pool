using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        readonly HashSet<string> wholeDevice=new HashSet<string>();

        void DeviceActions(StackPanel content,Device d,Pool[] available)
        {
            if(!String.IsNullOrEmpty(d.detail)) content.Children.Add(Detail(d.detail));
            if(d.port!=0)
            {
                bool vpn=d.mode=="tun";
                var label=Detail(vpn?"整机模式 · Android VPN":"轻量模式 · HTTP / HTTPS");
                var disconnect=Btn("断开并恢复",async ()=>await Send(new {action="disconnect",d.id}));
                if(vpn && d.state=="connected")
                {
                    var verify=Btn("验证整机出口",async ()=>{
                        if(Confirm("将通过模拟器内的 PPM Path Check 访问外部 HTTPS、STUN 和 DNS 服务，检测 TCP、UDP 和 DNS 路径。继续？"))
                            await Send(new {action="verifyVpn",d.id});
                    },true);
                    content.Children.Add(HeadingRow(Row(label,verify,disconnect)));
                    if(!String.IsNullOrEmpty(d.check)) content.Children.Add(Detail(d.check));
                }
                else content.Children.Add(HeadingRow(Row(label,disconnect)));
                return;
            }
            if(d.state!="available") return;
            if(available.Length==0)
            {
                content.Children.Add(HeadingRow(Btn("创建或启用代理池  →",()=>Navigate(1))));
                return;
            }
            bool tun=d.LocalEmulator && wholeDevice.Contains(d.id);
            var mode=new ComboBox {ItemsSource=d.LocalEmulator?new[]{"轻量代理","整机 VPN"}:new[]{"轻量代理"},
                SelectedIndex=tun?1:0,MinWidth=124,IsEnabled=d.LocalEmulator};
            var pools=new ComboBox {MinWidth=170};
            var help=Detail("");
            var start=Btn("一键接入",async ()=>{
                var pool=pools.SelectedItem as Pool;
                if(pool==null) return;
                string prompt=tun ? "将模拟器整机网络接入 "+pool.Address+"？\n会按需安装或更新 PPM Network Lab 和 PPM Path Check。请在模拟器中允许 VPN 连接，最长等待 60 秒。\n退出桌面版时会尝试断开本次 VPN。":
                    "将 Android 系统 HTTP 代理接入 "+pool.Address+"？\n退出时会尝试恢复原设置。";
                if(Confirm(prompt)) await Send(new {action="connect",d.id,pool.port,mode=tun?"tun":"light"});
            },true);
            Action refresh=()=>{
                tun=mode.SelectedIndex==1;
                if(tun) wholeDevice.Add(d.id); else wholeDevice.Remove(d.id);
                var eligible=available.Where(p=>!tun || p.protocol=="Mixed").ToArray();
                int chosen;
                choices.TryGetValue(d.id,out chosen);
                pools.ItemsSource=eligible;
                pools.SelectedItem=eligible.FirstOrDefault(p=>p.port==chosen) ?? eligible.FirstOrDefault();
                start.IsEnabled=eligible.Length>0;
                help.Text=eligible.Length==0 ? (tun?"请在「我的代理」启用非会话轮换的 Mixed 代理池。":"请先启用 HTTP 或 Mixed 代理池。"):
                    tun?"可覆盖游戏和普通应用。首次连接需要在模拟器中同意 VPN 授权。":"适合浏览器等使用 Android 系统代理的应用。";
            };
            foreach(var box in new[]{mode,pools})
            {
                box.DropDownOpened+=delegate {choosingPool=true;};
                box.DropDownClosed+=delegate {choosingPool=false;};
            }
            mode.SelectionChanged+=delegate {refresh();};
            pools.SelectionChanged+=delegate {if(pools.SelectedItem!=null) choices[d.id]=((Pool)pools.SelectedItem).port;};
            refresh();
            content.Children.Add(HeadingRow(Row(pools,mode,start)));
            content.Children.Add(help);
        }
    }
}
