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
        bool checkingPins;

        static string PinKey(Session.PinChange change)
        {
            return change.id+"|"+change.ip+"|"+change.pin;
        }

        async void PollEntryPins()
        {
            if(verify || session==null || checkingPins)return;
            if(Files.Now<nextPinCheck){ShowPendingPin();return;}
            checkingPins=true;
            var owner=session;
            try
            {
                var changes=await owner.FindPinChangesAsync(0);
                if(owner!=session || quitting)return;
                foreach(string key in dismissedPins.Where(p=>p.Value<=Files.Now).Select(p=>p.Key).ToArray())
                    dismissedPins.Remove(key);
                bool notify=false;
                var previous=new HashSet<string>(pendingPins.Values.Select(PinKey));
                pendingPins.Clear();
                foreach(var change in changes)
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
            finally {checkingPins=false;nextPinCheck=Files.Now+300000;}
        }

        async void ShowPendingPin()
        {
            if(verify || busy || modal || quitting || session==null || !MainWindow.IsActive ||
                !MainWindow.IsEnabled || choosingPool || scanningDevices)return;
            var change=pendingPins.Values.FirstOrDefault(c=>c.expires>Files.Now);
            if(change!=null)await ConfirmPinChange(change);
        }

        async Task<bool> CheckPortPin(int port)
        {
            if(verify || busy || quitting || session==null)return false;
            Working(true,true);
            Session.PinChange change;
            try {change=(await session.FindPinChangesAsync(port)).FirstOrDefault();}
            catch {return false;}
            finally {Working(false);if(quitting)Finish();}
            if(change==null || quitting)return false;
            return await ConfirmPinChange(change);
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
                Detail("入口地址未变。请通过可信渠道核对新指纹，无法确认时请取消。"),
                Detail("上次信任的 SHA-256"),FingerprintBox(change.previous),
                Detail("新证书 SHA-256"),FingerprintBox(change.pin),
                Detail("确认后仅信任此指纹，将使用节点凭据验证出口，再更新并复测端口。验证失败保留原配置。"),
                Detail("涉及端口 "+String.Join("、",change.affected)+"。重载可能短暂影响连接。")),
                ()=>"","信任并自动修复"))return false;

            Working(true,true);
            Notice("正在核对证书、验证出口并复测正式端口…");
            string error=null;
            try {await session.RenewPinAsync(change,change.pin);}
            catch(Exception ex){error=ex is UserError?ex.Message:"证书更新未完成，请检查网络和本地配置。";}
            finally {Working(false);}
            if(quitting){Finish();return true;}
            await Send(new {action="snapshot"},true);
            if(quitting || state==null)return true;
            Render();
            if(error==null)Notice(change.port+" 证书已更新，出口复测通过。");
            else
            {
                modal=true;
                try {MessageBox.Show(MainWindow,error,"入口证书更新",MessageBoxButton.OK,MessageBoxImage.Warning);}
                finally {modal=false;}
            }
            return true;
        }
    }
}
