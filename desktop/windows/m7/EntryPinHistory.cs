using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        internal enum PinTrust { Unknown, Certificate, PublicKey }

        // This journal lives inside one encrypted route. Observations, including
        // cancelled prompts and failed checks, never authorize a later renewal.
        sealed class PinHistory
        {
            public string smartRegion;
            public Dictionary<string,string> trusted=new Dictionary<string,string>();
            public List<PinEvent> events=new List<PinEvent>();

            internal static PinHistory Read(JObject route)
            {
                if(route==null)return new PinHistory();
                var history=route["pinHistory"]==null ? new PinHistory() : route["pinHistory"].ToObject<PinHistory>();
                string active=(string)route["pin"];
                if(!String.IsNullOrEmpty(active) && !history.trusted.ContainsKey(active))
                {
                    // Legacy profiles have only an exact certificate fingerprint.
                    history.trusted.Add(active,null);
                    history.Record(active,null,"原有信任",(long)route["verifiedAt"]);
                }
                return history;
            }

            internal PinTrust Match(string pin,string spki)
            {
                if(String.IsNullOrEmpty(pin))return PinTrust.Unknown;
                string known;
                if(trusted.TryGetValue(pin,out known))
                    return known==null || known==spki ? PinTrust.Certificate : PinTrust.Unknown;
                return !String.IsNullOrEmpty(spki) && trusted.ContainsValue(spki) ? PinTrust.PublicKey : PinTrust.Unknown;
            }

            internal bool Observe(string active,string pin,string spki)
            {
                var last=events.LastOrDefault();
                if(pin!=active)
                    return (last==null || last.pin!=pin) && Record(pin,spki,"发现变更",Files.Now);
                if(trusted[active]!=null)
                    return last!=null && last.pin!=active && Record(pin,spki,"恢复原证书",Files.Now);
                trusted[active]=spki;
                return Record(pin,spki,"已核对原证书公钥",Files.Now);
            }

            internal bool Record(string pin,string spki,string result,long time)
            {
                var last=events.LastOrDefault();
                if(last!=null && last.pin==pin && last.spki==spki && last.result==result)return false;
                events.Add(new PinEvent{pin=pin,spki=spki,result=result,time=time});
                if(events.Count>100)events.RemoveAt(0);
                return true;
            }

            internal void Commit(string pin,string spki,long time,bool smart=false)
            {
                var match=Match(pin,spki);
                trusted[pin]=spki;
                Record(pin,spki,smart?"智能自动 · 已验证应用":match==PinTrust.PublicKey?"同公钥 · 已验证应用":
                    match==PinTrust.Certificate?"已信任证书 · 已验证应用":"手动信任 · 已验证应用",time);
            }
        }

        internal sealed class PinEvent
        {
            public long time;
            public string pin,spki,result;
            [Newtonsoft.Json.JsonIgnore]
            public string Label
            {
                get {return DateTimeOffset.FromUnixTimeMilliseconds(time).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+
                    "   "+result+"   "+pin.Substring(0,10)+"…";}
            }
        }

        static bool SameEntry(JObject saved,EntryDraft draft)
        {
            return saved!=null && (string)saved["scope"]==draft.scope &&
                (string)saved["ip"]==draft.ip && (string)saved["network"]==draft.network;
        }

        PinTrust DraftTrust(EntryDraft draft)
        {
            JObject saved;
            if(!confirmedEntries.TryGetValue(draft.id,out saved) || !SameEntry(saved,draft))return PinTrust.Unknown;
            return PinHistory.Read(saved).Match(draft.pin,draft.spki);
        }

        void SaveHistory(string id,JObject saved,PinHistory history)
        {
            var route=(JObject)saved.DeepClone();
            route["pinHistory"]=JObject.FromObject(history);
            SaveRoute(id,route);
        }

        // Return a detached copy to the desktop dialog only.
        internal Task<Dictionary<string,PinEvent[]>> PinHistoryAsync(int port)
        {
            return Task.Run(()=>{
                lock(gate)
                {
                    Require(!closed && !overrideReadError,"无法读取入口记录。");
                    var result=new Dictionary<string,PinEvent[]>();
                    var pool=Pools().SingleOrDefault(p=>p.port==port);
                    Require(pool!=null,"端口已变化，请刷新。");
                    foreach(string id in pool.ids)
                    {
                        JObject saved;
                        if(!confirmedEntries.TryGetValue(id,out saved))continue;
                        var history=PinHistory.Read(saved);
                        if(history.events.Count==0)continue;
                        string label=(string)raw[id]["name"]+" · "+MaskEntry((string)saved["ip"]);
                        if(result.ContainsKey(label))label+=" · "+id;
                        result[label]=history.events.AsEnumerable().Reverse().ToArray();
                    }
                    return result;
                }
            });
        }
    }
}
