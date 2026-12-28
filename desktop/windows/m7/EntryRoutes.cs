using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Net.NetworkInformation;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // History may change independently. Only a verified live commit changes the route.
        readonly Dictionary<string,JObject> confirmedEntries=new Dictionary<string,JObject>();
        string OverrideFile {get{return Local("entry-overrides.json");}}
        JObject overrides;
        bool overrideReadError;

        string EntryScope(string accountId,string id)
        {
            var node=(JObject)raw[id].DeepClone();
            node.Remove("name");
            return SecretBox.Hex(accountId+"|"+id+"|"+Files.Json(node));
        }

        void LoadConfirmedEntries()
        {
            confirmedEntries.Clear();
            overrides=new JObject();
            overrideReadError=false;
            if(!File.Exists(OverrideFile))return;
            try
            {
                var data=Files.Parse(box.Open((string)Files.Read(OverrideFile)["protected"]));
                Require((int)data["version"]==1,"修复记录版本无效。");
                overrides=(JObject)data["routes"];
                var networks=new HashSet<string>(NetworkInterface.GetAllNetworkInterfaces()
                    .Where(n=>n.OperationalStatus==OperationalStatus.Up).Select(EntryNetwork));
                foreach(var source in Subs.Query("SELECT id,url_encrypted FROM subscriptions WHERE enabled=1 AND source_type='url'"))
                {
                    var key=AccountKey(box.Open((string)source["url_encrypted"]));
                    if(key==null)continue;
                    foreach(var node in view.nodes.Where(n=>n.providerId==(string)source["id"] && n.type=="trojan"))
                    {
                        var saved=overrides[node.id] as JObject;
                        if(saved!=null && ValidEntryIp((string)saved["ip"]) && networks.Contains((string)saved["network"]) &&
                            (string)saved["scope"]==EntryScope(key,node.id))
                            confirmedEntries[node.id]=saved;
                    }
                }
            }
            catch
            {
                confirmedEntries.Clear();
                overrideReadError=true;
            }
        }

        string CurrentAddress(string id)
        {
            JObject route;
            string ip;
            if(confirmedEntries.TryGetValue(id,out route))return (string)route["ip"];
            return importedRoutes.TryGetValue(id,out ip)?ip:(string)raw[id]["server"];
        }

        static string MaskEntry(string ip)
        {
            return ValidEntryIp(ip)?String.Join(".",ip.Split('.').Take(2))+".*.*":"订阅域名";
        }

        void SaveRoute(string id,JObject route)
        {
            Require(!overrideReadError,"无法读取修复记录，已保留原文件。");
            var next=(JObject)overrides.DeepClone();
            next[id]=route;
            Files.Save(OverrideFile,new {@protected=box.Seal(Files.Json(new {version=1,routes=next}))});
            overrides=next;
            confirmedEntries[id]=route;
        }

        void CommitEntry(EntryDraft draft,Action reload,Action check,Action rollback)
        {
            JObject previous;
            confirmedEntries.TryGetValue(draft.id,out previous);
            var route=draft.Route();
            confirmedEntries[draft.id]=route;
            try
            {
                reload();
                check();
                if(!String.IsNullOrEmpty(draft.pin))
                {
                    var history=PinHistory.Read(SameEntry(previous,draft)?previous:null);
                    history.Commit(draft.pin,draft.spki,(long)route["verifiedAt"],draft.smartRegion!=null);
                    route["pinHistory"]=JObject.FromObject(history);
                }
                SaveRoute(draft.id,route);
            }
            catch(Exception problem)
            {
                if(previous==null)confirmedEntries.Remove(draft.id);
                else confirmedEntries[draft.id]=previous;
                try {rollback();}
                catch
                {
                    LogOperation("entryRollback",false);
                    throw new UserError("新入口未保存，旧配置重载失败。请检查端口并重新打开桌面版。");
                }
                LogOperation("entryRollback",true);
                throw new UserError("已回滚到原入口。"+Error(problem));
            }
        }

        static void RequireHealthyEntry(Func<int> measure)
        {
            // The listener may be ready while the first outbound dial after
            // reload still fails. Always test the same node, never a sibling.
            for(int attempt=0;attempt<3;attempt++)
            {
                if(attempt>0)System.Threading.Thread.Sleep(300*attempt);
                if(measure()>=0)return;
            }
            throw new UserError("正式内核连续 3 次未能通过此节点访问 HTTPS 测试地址。");
        }

        static ProbeStatus RetestEntryPort(string protocol,string nodeName,Func<bool,JObject> check)
        {
            // Match the Test Connection button: Mixed displays HTTP on the row.
            bool socks=protocol=="SOCKS5";
            var primary=check(socks);
            string timing=(socks?"SOCKS5":"HTTP")+" "+primary["latencyMs"]+" ms";
            if(protocol=="Mixed")timing+=" · SOCKS5 "+check(true)["latencyMs"]+" ms";
            return ProbeStatus.Online(primary,timing+"\n已单独验证 "+nodeName+"。其他节点需要分别验证。");
        }

        void ApplyEntry(EntryDraft draft,Pool pool)
        {
            if(draft.smartRegion!=null)
            {
                Require(draft.country==draft.smartRegion,"智能自动验证的出口地区不匹配。");
                RequireSmartScope(draft,raw[draft.id]);
            }
            Require(!overrideReadError,"无法读取原有修复记录，已保留原文件。");
            Require(!sessions.Any() && !Pools().Any(p=>p.browserState=="running"),
                "请先结束活动代理会话并关闭已接入的浏览器。模拟器和其他设备可以保持接入。");
            Require(CoreAlive() && EntryTable.Owns(process.Id,pool.port),"端口不可用，请先恢复本地内核。");
            foreach(int port in draft.affected)probes.Remove(port);
            ProbeStatus verifiedPort=null;
            CommitEntry(draft,Reload,()=>{
                // The selected fallback may be a healthy sibling. Test the changed outbound
                // by name as well as the actual listener before accepting either result.
                RequireHealthyEntry(()=>Measure(draft.id,HealthUrl,8500));
                var regions=pool.ids.Select(id=>RegionFromName((string)raw[id]["name"])).Distinct().ToArray();
                string region=regions.Length==1?regions[0]:"ZZ";
                verifiedPort=RetestEntryPort(pool.protocol,(string)raw[draft.id]["name"],
                    socks=>CheckExit(process.Id,pool.port,socks,region));
                Require(EntryNetwork(DirectInterface(draft.ip))==draft.network,"复测期间网络发生变化。");
            },RestoreCore);
            // Only the upstream route changed. Keep the device journal, ADB
            // mappings and gateways intact, but retire results for the old route.
            foreach(var device in view.devices.Where(d=>draft.affected.Contains(d.port))){
                deviceReports.Remove(device.id);
                devices.ClearVpnReport(device.id);
                device.check=null;
            }
            probes[pool.port]=verifiedPort;
        }
    }
}
