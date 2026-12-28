using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // Kept in the desktop session only. Never serialize a pending approval
        // into snapshots, audit messages or the local HTTP API.
        internal sealed class PinChange
        {
            internal int port;
            internal int[] affected;
            internal string id,name,ip,scope,network,revision,previous,pin,spki;
            internal string smartRegion,country;
            internal PinTrust trust;
            internal bool Automatic {get{return trust!=PinTrust.Unknown || smartRegion!=null;}}
            internal JObject endpoint;
            internal long expires;

            internal bool Matches(PinChange current,long now)
            {
                return current!=null && now<expires && id==current.id && port==current.port &&
                    scope==current.scope && revision==current.revision && network==current.network &&
                    ip==current.ip && previous==current.previous && smartRegion==current.smartRegion && country==current.country;
            }
        }

        PinChange PinTarget(Pool pool,string id,Pool[] pools)
        {
            JObject saved;
            if(overrideReadError || pool==null || !pool.enabled || pool.stale || pool.strategy==Rotation ||
                !pool.ids.Contains(id) || !confirmedEntries.TryGetValue(id,out saved))return null;
            var node=view.nodes.FirstOrDefault(n=>n.id==id);
            if(node==null || !plans.ContainsKey(node.providerId) ||
                !plans[node.providerId].nodes.Any(n=>n.id==id) || !AllowsPin(raw[id]))return null;
            string old=(string)saved["pin"],ip=(string)saved["ip"];
            if(String.IsNullOrEmpty(old) || old.Length!=64 || !ValidEntryIp(ip) ||
                (string)saved["scope"]!=EntryScope(accounts[node.providerId],id))return null;
            var smartRegion=(string)saved.SelectToken("pinHistory.smartRegion");
            return new PinChange {
                id=id,port=pool.port,name=node.name,ip=ip,previous=old,scope=(string)saved["scope"],
                country=(string)saved["country"],smartRegion=ConcreteRegion(smartRegion)?smartRegion:null,
                expires=Files.Now+600000,
                network=(string)saved["network"],revision=RepairRevision(pool,id),
                affected=pools.Where(p=>p.ids.Contains(id)).Select(p=>p.port).ToArray(),
                endpoint=new JObject{{"port",(int)raw[id]["port"]},{"sni",(string)raw[id]["sni"]}}
            };
        }

        // Only the TCP/TLS handshake runs outside the gate. A slow upstream
        // must not block the desktop or the session's regular maintenance.
        internal Task<PinChange[]> FindPinChangesAsync(int port)
        {
            return Task.Run(()=>{
                PinChange[] targets;
                lock(gate)
                {
                    if(closed || confirmedEntries.Count==0)return new PinChange[0];
                    var pools=Pools();
                    targets=pools.Where(p=>port==0 || p.port==port)
                        .SelectMany(p=>p.ids.Select(id=>PinTarget(p,id,pools)))
                        .Where(t=>t!=null).GroupBy(t=>t.id).Select(g=>g.First()).ToArray();
                }
                var changes=new List<PinChange>();
                UserError unavailable=null;
                foreach(var target in targets)
                {
                    try
                    {
                        lock(gate)
                        {
                            if(closed)break;
                            Require(EntryNetwork(DirectInterface(target.ip))==target.network,
                                "当前网络与保存入口时不同，请恢复原网络。");
                        }
                        var observed=InspectCertificate(target.endpoint,target.ip,true);
                        if(observed==null)continue;
                        lock(gate)
                        {
                            if(closed)break;
                            var pools=Pools();
                            var pool=pools.SingleOrDefault(p=>p.port==target.port);
                            if(!target.Matches(PinTarget(pool,target.id,pools),Files.Now))continue;
                            Require(EntryNetwork(DirectInterface(target.ip))==target.network,"检测期间网络已变化。");
                            var saved=confirmedEntries[target.id];
                            var history=PinHistory.Read(saved);
                            if(history.Observe(target.previous,observed.pin,observed.spki))
                                SaveHistory(target.id,saved,history);
                            if(observed.pin==target.previous)continue;
                            target.pin=observed.pin;
                            target.spki=observed.spki;
                            target.trust=history.Match(target.pin,target.spki);
                            changes.Add(target);
                        }
                    }
                    catch(UserError error){unavailable=error;}
                }
                // Keep background polling quiet. A user-initiated test needs the
                // reason the certificate could not be checked on this route.
                if(port!=0 && changes.Count==0 && unavailable!=null)throw unavailable;
                return changes.ToArray();
            });
        }

        void RequireIdleForRenewal()
        {
            // Mihomo serializes an empty connection list as JSON null.
            var connections=Controller("/connections")["connections"];
            Require(connections!=null && (connections.Type==JTokenType.Null ||
                connections.Type==JTokenType.Array && !connections.HasValues) && sessions.Count==0 &&
                !Pools().Any(p=>p.browserState=="running"),
                "有活动连接或无法确认空闲状态。请结束代理会话后再点「修复入口」，无需重新采集。");
        }

        // A null approval requests automatic renewal. Never trust a classification
        // cached by the UI. Re-read the scoped journal and recheck both hashes.
        static void AuthorizeRenewal(PinHistory history,PinChange change,string approvedPin,CertificateIdentity live)
        {
            Require(live!=null && live.pin!=change.previous && live.pin==change.pin && live.spki==change.spki,
                "证书再次变化，已停止更新。请重新检查。");
            bool smart=ConcreteRegion(history.smartRegion) && history.smartRegion==change.smartRegion;
            Require(approvedPin==null ? history.Match(live.pin,live.spki)!=PinTrust.Unknown || smart : approvedPin==live.pin,
                "请先核对并确认新证书和公钥指纹。");
        }

        internal Task RenewPinAsync(PinChange change,string approvedPin)
        {
            return Task.Run(()=>{
                lock(gate)
                {
                    Require(!closed,"请重新打开桌面版。");
                    bool applied=false;
                    bool smart=false;
                    PinHistory history=null;
                    string stage="核对节点和连接状态";
                    try
                    {
                        var pools=Pools();
                        var pool=pools.SingleOrDefault(p=>p.port==change.port);
                        var target=PinTarget(pool,change.id,pools);
                        Require(change.Matches(target,Files.Now),"证书提示已过期或入口已变化，请重新检查。");
                        RequireIdleForRenewal();
                        stage="检查网络和入口证书";
                        Require(EntryNetwork(DirectInterface(target.ip))==target.network,"网络已变化，请重新检查。");
                        var live=InspectCertificate(target.endpoint,target.ip,true);
                        history=PinHistory.Read(confirmedEntries[target.id]);
                        AuthorizeRenewal(history,change,approvedPin,live);
                        smart=approvedPin==null && history.Match(live.pin,live.spki)==PinTrust.Unknown;
                        var draft=new EntryDraft{id=target.id,ip=target.ip,scope=target.scope,network=target.network,
                            smartRegion=smart?history.smartRegion:null,
                            pin=live.pin,spki=live.spki,affected=target.affected,revision=target.revision};
                        stage="独立验证入口和出口";
                        draft.country=VerifyIsolated(draft,raw[target.id],pool);
                        stage="重载并复测正式端口";
                        if(!smart)RequireIdleForRenewal();
                        Require(EntryNetwork(DirectInterface(target.ip))==target.network,"验证期间网络已改变。");
                        ApplyEntry(draft,pool);
                        applied=true;
                    }
                    catch(Exception problem)
                    {
                        JObject saved;
                        if(history!=null && confirmedEntries.TryGetValue(change.id,out saved) &&
                            (string)saved["pin"]==change.previous && history.Record(change.pin,change.spki,stage+"失败",Files.Now))
                        {
                            try {SaveHistory(change.id,saved,history);}
                            catch { /* Preserve the original verification or rollback error. */ }
                        }
                        if(problem is UserError)throw;
                        // Keep exception text (potentially containing routes or credentials) private.
                        string reason=problem is UnauthorizedAccessException?"文件访问被拒绝":
                            problem is System.IO.IOException?"读写或连接中断":"操作异常";
                        throw new UserError(stage+"失败，"+reason+"。");
                    }
                    finally {LogOperation(smart?"entrySmartRenew":approvedPin==null?"entryAutoRenew":"entryRenew",applied);}
                }
            });
        }
    }
}
