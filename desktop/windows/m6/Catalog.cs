using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        readonly long started=Files.Now;
        static readonly JObject regions=Files.Parse(Files.Resource("regions.json"));
        static readonly string[][] labels=regions["labels"].ToObject<string[][]>();
        readonly Dictionary<string,string> regionByName=new Dictionary<string,string>();
        static bool Latin(char c) {return c>='a' && c<='z';}
        static string RegionFromName(string name)
        {
            string original=name.Normalize(NormalizationForm.FormKC).Trim();
            string lower=original.ToLowerInvariant();
            foreach(var item in labels)
            {
                string key=item[0];
                int i=lower.IndexOf(key,StringComparison.Ordinal);
                if(i<0)continue;
                int end=i+key.Length;
                if(Latin(key[0]) && (i>0 && Latin(lower[i-1]) || end<lower.Length && Latin(lower[end])))continue;
                return item[1];
            }
            var flag=Regex.Match(original,@"(?:\uD83C[\uDDE6-\uDDFF]){2}");
            if(flag.Success)
            {
                string code=new string(new[]{(char)(flag.Value[1]-0xDDE6+'A'),(char)(flag.Value[3]-0xDDE6+'A')});
                if(regions["info"][code]!=null)return code;
            }
            if(Regex.IsMatch(original,"剩余流量|剩餘流量|套餐到期|流量重置"))return "ZZ";
            foreach(Match match in Regex.Matches(original,@"(?:^|[\s|_\-\[【(])([A-Z]{2})(?=$|[\s\d|_\-\]】)])"))
            {
                string code=match.Groups[1].Value;
                if(code=="UK")return "GB";
                if(regions["info"][code]!=null)return code;
            }
            return "ZZ";
        }
        string RegionFor(Node node)
        {
            string code;
            if(!regionByName.TryGetValue(node.name,out code))
                regionByName[node.name]=code=RegionFromName(node.name);
            return code;
        }
        object PublicCatalog()
        {
            var recent=Metrics.Query(@"SELECT o.target_id,o.latency_ms,o.successes FROM observations o JOIN
                (SELECT max(id) latest FROM observations WHERE kind='node' GROUP BY target_id) t ON o.id=t.latest")
                .ToDictionary(r=>(string)r["target_id"]);
            var nodes=view.nodes.Select(n=>{
                var code=RegionFor(n);
                var info=regions["info"][code];
                JObject sample;
                recent.TryGetValue(n.id,out sample);
                return new {n.id,n.name,n.providerId,n.provider,n.type,code,country=(string)info["country"],flag=(string)info["flag"],
                    delay=sample==null?null:(int?)sample["latency_ms"],healthy=sample==null?null:(bool?)((int)sample["successes"]>0)};
            }).ToArray();
            var countries=nodes.GroupBy(n=>n.code).Select(g=>new {name=g.First().country,code=g.Key,flag=g.First().flag,count=g.Count()})
                .OrderByDescending(r=>r.count).ToArray();
            return new {source="Windows",updatedAt=DateTime.UtcNow.ToString("o"),nodes,countries,
                providers=view.subscriptions.Where(s=>s.enabled).Select(PublicSub).ToArray(),listeners=PublicPorts()};
        }
        object PublicStatus(Pool p)
        {
            var map=Controller("/proxies")["proxies"] as JObject ?? new JObject();
            var group=map["PPM-"+p.port];
            string active=group==null?null:(string)group["now"];
            var id=p.ids.FirstOrDefault(x=>"ppm-node-"+x==active);
            var nodes=p.ids.Select(x=>{
                var item=map["ppm-node-"+x];
                var history=item==null?null:item["history"] as JArray;
                var last=history==null?null:history.Last;
                return new {nodeId=x,nodeName=raw.ContainsKey(x)?(string)raw[x]["name"]:"缺失节点",
                    healthy=item==null?null:(bool?)item["alive"],
                    history=last==null?new JArray():new JArray(new JObject{{"time",last["time"]},{"delay",last["delay"]}})};
            }).ToArray();
            return new {p.port,p.strategy,activeNodeId=id,activeNodeName=id==null?null:(string)raw[id]["name"],
                reachable=p.enabled && EntryTable.Owns(process.Id,p.port) && Listening(p.port),nodes};
        }
    }
}
