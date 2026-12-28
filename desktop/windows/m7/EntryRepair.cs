using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        sealed class EntryDraft
        {
            internal string ticket=SecretBox.Token();
            internal long expires=Files.Now+600000;
            internal string id,ip,scope,revision,pin,spki,network,country,smartRegion;
            internal int[] affected;
            internal bool captured,inspected;
            internal JObject Route()
            {
                return JObject.FromObject(new {ip,scope,network,pin,country,verifiedAt=Files.Now});
            }
        }

        EntryDraft draftEntry;

        static bool CanConfirmPin(JObject node,bool captured)
        {
            return captured && AllowsPin(node);
        }

        static bool AllowsPin(JObject node)
        {
            return (bool?)node["skip-cert-verify"]==true && String.IsNullOrEmpty((string)node["fingerprint"]);
        }

        string RepairRevision(Pool pool,string id)
        {
            return SecretBox.Hex(Files.Json(ports)+"|"+pool.port+"|"+CurrentAddress(id)+"|"+raw[id]["name"]);
        }

        EntryDraft RequireDraft(string ticket,string id,string scope,string revision)
        {
            var current=draftEntry;
            Require(current!=null && current.ticket==ticket && current.id==id &&
                current.scope==scope && current.revision==revision && current.expires>=Files.Now,
                "修复已过期，或订阅和端口配置发生变化，请重新开始。");
            return current;
        }

        static string EntryHealth(JToken proxy)
        {
            if(proxy==null || proxy["history"]==null || !proxy["history"].HasValues)return "未检测";
            return (bool?)proxy["alive"]==true?"上次检测正常":"上次检测失败";
        }

        object EntryPlan(Pool pool)
        {
            draftEntry=null;
            var network=NetworkId();
            var health=Controller("/proxies")["proxies"];
            var options=new JArray();
            foreach(string id in pool.ids)
            {
                var provider=view.nodes.First(n=>n.id==id).providerId;
                if(!plans.ContainsKey(provider) || !plans[provider].nodes.Any(n=>n.id==id))continue;
                string scope=CandidateScope(provider,id,network);
                var saved=savedCandidates.Where(row=>(string)row["scope"]==scope && Fresh(row) &&
                    (int)row["count"]>=2 && (string)row["ip"]!=CurrentAddress(id) && ValidEntryIp((string)row["ip"]))
                    .OrderByDescending(row=>(long)row["passed"]).Select(row=>new {
                        record=(string)row["id"],address=MaskEntry((string)row["ip"]),country=(string)row["country"]}).ToArray();
                var node=raw[id];
                string status=EntryHealth(health["ppm-node-"+id]);
                options.Add(JObject.FromObject(new {id,name=(string)node["name"],address=MaskEntry(CurrentAddress(id)),
                    status,confirmed=confirmedEntries.ContainsKey(id),saved}));
            }
            Require(options.Count>0,"该代理池没有支持入口修复的节点。");
            return new {options};
        }

        object RepairEntry(string action,JObject input)
        {
            int port=(int)input["port"];
            var pool=Pools().SingleOrDefault(p=>p.port==port);
            Require(pool!=null && pool.enabled && !pool.stale && pool.strategy!=Rotation,"请使用已启用且节点有效的非会话代理池。");
            Require(!overrideReadError,"修复记录无法读取，已保留原文件。请检查用户数据。");
            Require(CoreAlive() && EntryTable.Owns(process.Id,port),"本地端口未正常监听，请检查内核。");
            if(action=="entryPlan")return EntryPlan(pool);
            string id=(string)input["id"];
            Require(pool.ids.Contains(id),"节点已变化，请重新开始。");
            var provider=view.nodes.First(n=>n.id==id).providerId;
            Require(plans.ContainsKey(provider) && plans[provider].nodes.Any(n=>n.id==id),"订阅已变化，请重新选择节点。");
            var source=raw[id];
            var accountId=accounts[provider];
            if(action=="entryReady")
            {
                var client=SelectedClient(accountId,(string)source["name"]);
                CheckedClientSockets(client,new int[0]);
                return new {client.listener};
            }
            string scope=EntryScope(accountId,id),revision=RepairRevision(pool,id);
            if(action=="entryCapture")
            {
                draftEntry=null;
                string record=(string)input["record"];
                var draft=new EntryDraft{id=id,scope=scope,revision=revision,captured=String.IsNullOrEmpty(record),
                    affected=Pools().Where(p=>p.ids.Contains(id)).Select(p=>p.port).ToArray()};
                if(draft.captured)
                {
                    var name=(string)source["name"];
                    Require(plans[provider].nodes.Count(n=>Comparable(n.name)==Comparable(name))==1,
                        "当前订阅有重名节点，无法确认归属。");
                    draft.ip=CaptureAddress(accountId,name,(int)source["port"]);
                }
                else
                {
                    var row=savedCandidates.SingleOrDefault(r=>(string)r["id"]==record);
                    Require(row!=null && Fresh(row) && (int)row["count"]>=2 &&
                        (string)row["scope"]==CandidateScope(provider,id,NetworkId()),"历史验证已失效，请重新采集。");
                    draft.ip=(string)row["ip"];
                }
                Require(ValidEntryIp(draft.ip),"入口地址不受支持。");
                draftEntry=draft;
                return new {draft.ticket,address=MaskEntry(draft.ip),draft.affected,same=draft.ip==CurrentAddress(id)};
            }

            var current=RequireDraft((string)input["ticket"],id,scope,revision);
            var network=EntryNetwork(DirectInterface(current.ip));
            if(action=="entryInspect")
            {
                current.inspected=false;
                current.country=null;
                current.network=network;
                var certificate=InspectCertificate(source,current.ip,false);
                current.pin=certificate==null?null:certificate.pin;
                current.spki=certificate==null?null:certificate.spki;
                bool trusted=AllowsPin(source) && DraftTrust(current)!=PinTrust.Unknown;
                JObject previous;
                current.smartRegion=null;
                if(current.pin!=null && !trusted && AllowsPin(source) &&
                    confirmedEntries.TryGetValue(id,out previous) && SameEntry(previous,current))
                    current.smartRegion=PinHistory.Read(previous).smartRegion;
                bool smart=ConcreteRegion(current.smartRegion);
                Require(current.pin==null || trusted || smart || CanConfirmPin(source,current.captured),
                    "证书不受信任。仅允许对原订阅已开启兼容且刚从官方客户端采集的入口确认指纹。");
                current.inspected=true;
                bool pinChanged=current.pin!=null && confirmedEntries.TryGetValue(id,out previous) &&
                    (string)previous["ip"]==current.ip && !String.IsNullOrEmpty((string)previous["pin"]) &&
                    (string)previous["pin"]!=current.pin;
                return new {current.pin,current.spki,pinChanged,trusted,smart};
            }
            Require(current.inspected && current.network==network,"网络已变化，请重新检查。");
            if(action=="entryVerify")
            {
                current.country=null;
                Require(current.pin==null || ConcreteRegion(current.smartRegion) ||
                    (AllowsPin(source) && DraftTrust(current)!=PinTrust.Unknown) ||
                    ((bool?)input["confirmPin"]==true && CanConfirmPin(source,current.captured)),
                    "请先确认当前入口的证书指纹。");
                current.country=VerifyIsolated(current,source,pool);
                return new {current.country};
            }
            Require(action=="entryApply" && !String.IsNullOrEmpty(current.country),"请先完成独立验证。");
            draftEntry=null;
            ApplyEntry(current,pool);
            return new {applied=true};
        }
    }
}
