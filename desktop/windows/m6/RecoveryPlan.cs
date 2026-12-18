using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // Mapping is part of the reviewed plan digest. API callers keep their explicit port numbers.
        static List<string> MapRecoveryPorts(JObject data,bool desktopDialog)
        {
            var mapping=new List<string>();
            if(!desktopDialog)return mapping;
            var source=(JObject)data["ports"]["ports"];
            var mapped=new JObject();
            foreach(var prop in source.Properties())
            {
                int port=Int32.Parse(prop.Name);
                int target=port>=17900 && port<18000?29600+port-17900:port;
                Require(mapped[target.ToString()]==null,"恢复包映射后存在重复端口，未应用。");
                if(target!=port)mapping.Add(port+" → "+target);
                var pool=(JObject)prop.Value.DeepClone();
                if(pool["port"]!=null)pool["port"]=target;
                mapped[target.ToString()]=pool;
            }
            data["ports"]["ports"]=mapped;
            return mapping;
        }

        static void ValidateRecoverySubscriptions(JArray subscriptions)
        {
            var ids=new HashSet<string>();
            foreach(var sub in subscriptions)
            {
                string url=(string)sub["url"];
                Require(!String.IsNullOrWhiteSpace((string)sub["id"]) && ids.Add((string)sub["id"]) &&
                    !String.IsNullOrWhiteSpace((string)sub["name"]) &&
                    new[]{"inline","legacy","url"}.Contains((string)sub["sourceType"]) &&
                    ((string)sub["sourceType"]!="url" || !String.IsNullOrWhiteSpace(url)) &&
                    (int)sub["priority"]>=-10000 && (int)sub["priority"]<=10000 &&
                    (int)sub["refreshIntervalSeconds"]>=60 && (int)sub["refreshIntervalSeconds"]<=604800,
                    "恢复包的订阅标识、来源或刷新参数无效。");
                if(url!=null)ValidateHealth(url);
                var snap=sub["snapshot"] as JObject;
                if(snap!=null)Require(SecretBox.Hex((string)snap["content"])==(string)snap["contentHash"] &&
                    (int)snap["nodeCount"]==sub["nodes"].Count(n=>(bool)n["active"]),"恢复包的订阅快照不一致。");
                var keys=new HashSet<string>();
                foreach(var node in sub["nodes"])
                {
                    var rawNode=node["raw"] as JObject;
                    int port;
                    Require(rawNode!=null && !String.IsNullOrWhiteSpace((string)node["id"]) &&
                        !String.IsNullOrWhiteSpace((string)node["stableKey"]) && keys.Add((string)node["stableKey"]) &&
                        Normal(rawNode,"type")!="" && Normal(rawNode,"server")!="" && Normal(rawNode,"name")!="" &&
                        Int32.TryParse(Normal(rawNode,"port"),out port) && port>0 && port<=65535,"恢复包内的节点或稳定标识无效。");
                }
            }
        }
    }
}
