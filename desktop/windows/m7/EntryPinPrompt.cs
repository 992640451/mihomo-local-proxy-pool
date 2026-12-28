using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ProxyPortManager
{
    internal sealed partial class DesktopApp
    {
        readonly Dictionary<string,Session.PinChange> pendingPins=new Dictionary<string,Session.PinChange>();
        readonly Dictionary<string,long> dismissedPins=new Dictionary<string,long>();
        long nextPinCheck;
        long pinRetryDue;
        bool retryingPins;
        int pinSettingsVersion;
        bool checkingPins;

        static string PinKey(Session.PinChange change)
        {
            return change.scope+"|"+change.network+"|"+change.ip+"|"+change.pin;
        }

        async void PollEntryPins()
        {
            if(verify || session==null || checkingPins)return;
            if(Files.Now<nextPinCheck && (pinRetryDue==0 || Files.Now<pinRetryDue)){ShowPendingPin();return;}
            checkingPins=true;
            retryingPins=pinRetryDue!=0;
            pinRetryDue=0;
            var owner=session;
            int settingsVersion=pinSettingsVersion;
            try
            {
                var changes=await owner.FindPinChangesAsync(0);
                if(owner!=session || quitting || settingsVersion!=pinSettingsVersion)return;
                foreach(var automatic in changes.Where(c=>c.Automatic))
                {
                    if(busy || modal || choosingPool || scanningDevices)break;
                    await ApplyPinChange(automatic,true);
                    if(owner!=session || quitting)return;
                }
                foreach(string key in dismissedPins.Where(p=>p.Value<=Files.Now).Select(p=>p.Key).ToArray())
                    dismissedPins.Remove(key);
                bool notify=false;
                var previous=new HashSet<string>(pendingPins.Values.Select(PinKey));
                pendingPins.Clear();
                foreach(var change in changes.Where(c=>!c.Automatic))
                {
                    if(dismissedPins.ContainsKey(PinKey(change)))continue;
                    pendingPins[change.id]=change;
                    if(!previous.Contains(PinKey(change)))notify=true;
                }
                if(notify && !MainWindow.IsActive && tray!=null)
                    tray.ShowBalloonTip(6000,"入口证书已变化","打开代理管理器核对新指纹，无需重新采集。",
                        System.Windows.Forms.ToolTipIcon.Warning);
                ShowPendingPin();
            }
            catch { /* Ignore a failed background check. Manual repair stays available. */ }
            finally {checkingPins=false;retryingPins=false;nextPinCheck=settingsVersion==pinSettingsVersion?Files.Now+300000:0;}
        }

        async void ShowPendingPin()
        {
            if(verify || busy || modal || quitting || session==null || !MainWindow.IsActive ||
                !MainWindow.IsEnabled || choosingPool || scanningDevices)return;
            var change=pendingPins.Values.FirstOrDefault(c=>c.expires>Files.Now);
            if(change!=null)await ConfirmPinChange(change);
        }

        async Task<bool> CheckPortPin(int port,bool afterProbe=false)
        {
            if(verify || busy || quitting || session==null)return false;
            Working(true,true);
            Session.PinChange[] changes;
            try {changes=await session.FindPinChangesAsync(port);}
            catch(Exception error)
            {
                if(afterProbe && !quitting)
                {
                    string reason=error is UserError?error.Message:"请检查本机网络和入口记录。";
                    Notice(port+" 连接失败，入口证书检查暂停。"+reason,true);
                    pinRetryDue=Files.Now+30000;
                }
                return false;
            }
            finally {Working(false);if(quitting)Finish();}
            if(quitting)return false;
            bool handled=false;
            foreach(var change in changes.OrderBy(c=>!c.Automatic))
            {
                if(quitting || session==null)break;
                if(!change.Automatic)return await ConfirmPinChange(change) || handled;
                await ApplyPinChange(change,false);
                handled=true;
            }
            return handled;
        }

        static TextBox FingerprintBox(string value)
        {
            return new TextBox{Text=value,IsReadOnly=true,FontFamily=new FontFamily("Consolas"),
                FontSize=13,TextWrapping=TextWrapping.Wrap,IsUndoEnabled=false};
        }

        async Task<bool> ConfirmPinChange(Session.PinChange change)
        {
            pendingPins.Remove(change.id);
            dismissedPins[PinKey(change)]=Files.Now+3600000;
            if(!Form("入口证书已变化",Column(
                Detail(change.name+"   ·   "+change.ip+":"+change.endpoint["port"]),
                Detail("证书和公钥均未信任。请通过可信渠道核对新指纹，无法确认时请取消。"),
                Detail("上次信任的 SHA-256"),FingerprintBox(change.previous),
                Detail("新证书 SHA-256"),FingerprintBox(change.pin),
                Detail("新公钥 SPKI SHA-256"),FingerprintBox(change.spki),
                Detail("确认后将使用节点凭据验证出口并复测。通过后，同一入口再次使用此证书或公钥时将自动验证更新。"),
                Detail("涉及端口 "+String.Join("、",change.affected)+"。重载可能短暂影响连接。")),
                ()=>"","信任并自动修复"))return false;

            await ApplyPinChange(change,false);
            return true;
        }

        async Task ApplyPinChange(Session.PinChange change,bool background)
        {
            pendingPins.Remove(change.id);
            bool automatic=change.Automatic;
            Working(true,true);
            Notice("正在核对证书、验证出口并复测正式端口…");
            string error=null;
            try {await session.RenewPinAsync(change,automatic?null:change.pin);}
            catch(Exception ex){error=ex is UserError?ex.Message:"证书更新未完成，请检查网络和本地配置。";}
            finally {Working(false);}
            if(quitting){Finish();return;}
            await Send(new {action="snapshot"},true);
            if(quitting || state==null)return;
            Render();
            if(error==null)Notice(change.port+(automatic?" 已自动更新证书":" 证书已更新")+"，出口复测通过。");
            else if(background || automatic)
            {
                // A failed interactive test may coincide with a rotation. Retry
                // once soon, then return to normal polling without a modal dialog.
                if(!retryingPins)pinRetryDue=Files.Now+30000;
                Notice(change.port+" 自动更新未完成。"+error+" 将在下次检测时自动重试。",true);
            }
            else
            {
                modal=true;
                try {MessageBox.Show(MainWindow,error,"入口证书更新",MessageBoxButton.OK,MessageBoxImage.Warning);}
                finally {modal=false;}
            }
        }

        async void ShowPinHistory(int port)
        {
            if(busy || quitting || session==null)return;
            Working(true,true);
            Dictionary<string,Session.PinEvent[]> history;
            try {history=await session.PinHistoryAsync(port);}
            catch {Notice("无法读取证书历史，请检查本地配置。",true);return;}
            finally {Working(false);if(quitting)Finish();}
            if(quitting)return;
            if(history.Count==0){Notice(port+" 当前入口尚无证书记录。");return;}
            var nodes=new ComboBox{ItemsSource=history.Keys.ToArray(),SelectedIndex=0};
            var events=new ListBox{Height=192,FontSize=13};
            var cert=FingerprintBox("");
            var key=FingerprintBox("");
            events.SelectionChanged+=delegate{
                var selected=events.SelectedItem as Session.PinEvent;
                cert.Text=selected==null?"":selected.pin;
                key.Text=selected==null?"":selected.spki??"旧版未记录公钥";
            };
            events.DisplayMemberPath="Label";
            Action refresh=()=>{
                events.ItemsSource=history[(string)nodes.SelectedItem];
                events.SelectedIndex=0;
            };
            nodes.SelectionChanged+=delegate{refresh();};
            refresh();
            Form("证书变化历史 · "+port,Column(nodes,
                Detail("按本地时间显示当前入口最近 100 条记录。仅发现变更不会授予信任。"),
                events,Detail("证书 SHA-256"),cert,Detail("公钥 SPKI SHA-256"),key),()=>"","关闭");
        }
    }
}
