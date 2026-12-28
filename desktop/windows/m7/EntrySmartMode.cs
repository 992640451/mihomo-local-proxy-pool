using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // The setting is stored with the encrypted route, never on the pool.
        // A pool may contain several nodes, or share a node with other ports.
        internal Task<PinChange[]> SmartOptionsAsync(int port)
        {
            return Task.Run(()=>{
                lock(gate)
                {
                    Require(!closed && !overrideReadError,"无法读取入口配置。");
                    var pools=Pools();
                    var pool=pools.SingleOrDefault(p=>p.port==port);
                    Require(pool!=null,"端口已变化，请刷新。");
                    return pool.ids.Distinct().Select(id=>PinTarget(pool,id,pools))
                        .Where(t=>t!=null).ToArray();
                }
            });
        }

        static bool ConcreteRegion(string region)
        {
            return region!=null && region.Length==2 && region!="EU" && region!="ZZ" &&
                region.All(c=>c>='A' && c<='Z');
        }

        static void ChangeSmartMode(JObject saved,PinChange current,bool enabled)
        {
            var region=(string)saved["country"];
            Require(!enabled || ConcreteRegion(region),"请先验证该节点的出口地区。");
            var history=PinHistory.Read(saved);
            history.smartRegion=enabled?region:null;
            history.Record(current.previous,history.trusted[current.previous],
                enabled?"开启智能自动模式":"关闭智能自动模式",Files.Now);
            saved["pinHistory"]=JObject.FromObject(history);
        }

        internal Task SetSmartModeAsync(PinChange selected,bool enabled)
        {
            return Task.Run(()=>{
                lock(gate)
                {
                    Require(!closed && !overrideReadError,"无法修改入口配置。");
                    var pools=Pools();
                    var pool=pools.SingleOrDefault(p=>p.port==selected.port);
                    var current=PinTarget(pool,selected.id,pools);
                    Require(selected.Matches(current,Files.Now),"节点或入口已变化，请重新打开设置。");
                    if(enabled)
                        Require(EntryNetwork(DirectInterface(current.ip))==current.network,
                            "当前网络与验证入口时不同，无法开启智能自动模式。");
                    var route=(JObject)confirmedEntries[current.id].DeepClone();
                    ChangeSmartMode(route,current,enabled);
                    SaveRoute(current.id,route);
                    LogOperation(enabled?"entrySmartOn":"entrySmartOff",true);
                }
            });
        }

        static void RequireStableCertificate(EntryDraft draft,Func<CertificateIdentity> inspect)
        {
            for(int i=0;i<3;i++)
            {
                var observed=inspect();
                Require(observed!=null && observed.pin==draft.pin && observed.spki==draft.spki,
                    "三次检测的证书或公钥不一致，已停止自动更新。");
            }
        }

        void RequireSmartScope(EntryDraft draft,JObject source)
        {
            JObject saved;
            Require(confirmedEntries.TryGetValue(draft.id,out saved) && SameEntry(saved,draft) &&
                AllowsPin(source) && ConcreteRegion(draft.smartRegion) &&
                PinHistory.Read(saved).smartRegion==draft.smartRegion &&
                (string)saved["country"]==draft.smartRegion,"智能自动模式已关闭或入口发生变化。");
            RequireIdleForRenewal();
        }

        void CheckSmartEntry(EntryDraft draft,JObject source)
        {
            RequireSmartScope(draft,source);
            int attempts=0;
            RequireStableCertificate(draft,()=>{
                if(attempts++>0)System.Threading.Thread.Sleep(350);
                Require(EntryNetwork(DirectInterface(draft.ip))==draft.network,"检测期间网络发生变化。");
                return InspectCertificate(source,draft.ip,true);
            });
        }
    }

    internal sealed partial class DesktopApp
    {
        async void EditSmartMode(int port)
        {
            if(busy || quitting || session==null)return;
            Working(true,true);
            Session.PinChange[] options;
            try {options=await session.SmartOptionsAsync(port);}
            catch {Notice("无法读取入口配置，请刷新后重试。",true);return;}
            finally {Working(false);if(quitting)Finish();}
            if(quitting)return;
            if(options.Length==0){Notice("请先用「修复入口」验证并保存该节点的入口证书。");return;}
            var nodes=new ComboBox{ItemsSource=options.Select(t=>t.name+"   ·   "+
                (t.smartRegion==null?"关闭":"已开启")).ToArray()};
            var toggle=new CheckBox{Content="为此节点开启智能自动模式",Margin=new Thickness(0,10,0,8)};
            var scope=Detail("");
            nodes.SelectionChanged+=delegate{
                if(nodes.SelectedIndex<0)return;
                var item=options[nodes.SelectedIndex];
                scope.Text="涉及端口 "+String.Join("、",item.affected)+"    已验证地区 "+item.country;
                toggle.IsChecked=item.smartRegion!=null;
            };
            nodes.SelectedIndex=0;
            if(!Form("智能自动模式 · "+port,Column(Detail("选择已保存入口的节点"),nodes,scope,toggle,
                Detail("开启后，原网络和入口下即使证书和公钥都变了，也会自动复测。连续三次指纹一致后，将使用节点凭据验证 HTTP 和 SOCKS5 出口。"),
                Detail("指纹一致和地区正确无法证明服务端身份。若入口被冒用，节点认证信息可能泄露。"),
                Detail("关闭后保留已验证的证书和公钥，遇到全新公钥会再次询问。")),
                ()=>nodes.SelectedIndex<0?"请选择节点。":"","保存"))return;
            var selected=options[nodes.SelectedIndex];
            bool enabled=toggle.IsChecked==true;
            if(enabled==(selected.smartRegion!=null))return;
            Working(true,true);
            try
            {
                await session.SetSmartModeAsync(selected,enabled);
                pinSettingsVersion++;
                pendingPins.Remove(selected.id);
                nextPinCheck=0;
                Notice(selected.name+(enabled?" 已开启智能自动模式。":" 已关闭智能自动模式。"));
            }
            catch(Exception ex){Notice(ex is UserError?ex.Message:"智能自动模式保存失败。",true);}
            finally {Working(false);if(quitting)Finish();}
        }
    }
}
