using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // Unlike background sampling, a foreground capture requires an active mixed listener.
        // Verify both the selected profile and the pair of local client/core sockets.
        sealed class ClientSelection
        {
            internal int core,client,listener;
            internal string profileId;
        }

        static bool SelectedNode(JObject row,string accountId,string name)
        {
            if(row==null || AccountKey((string)row["url"],true)!=accountId)return false;
            var map=Files.Parse((string)row["selected_map"]??"{}");
            string group=(string)row["current_group_name"];
            return !String.IsNullOrEmpty(group) && Comparable((string)map[group]??"")==Comparable(name);
        }

        static ClientSelection SelectedClient(string accountId,string name)
        {
            var file=ClientDatabase();
            Require(file!=null,"未找到自由猫客户端。请打开客户端并连接目标节点。");
            var value=Files.Read(Path.Combine(Path.GetDirectoryName(file),"shared_preferences.json"))["flutter.config"];
            var config=value as JObject ?? Files.Parse((string)value);
            var c=new ClientSelection{core=SingleProcess("ziyoumaoCore"),client=SingleProcess("ziyoumao"),
                listener=(int?)config.SelectToken("patchClashConfig.mixed-port")??0,profileId=(string)config["currentProfileId"]};
            Require(c.core>0 && c.client>0 && c.listener>0 && c.listener<=65535,
                "请只运行一个自由猫客户端，并开启本地混合代理端口。");
            using(var db=new Database(file))
            {
                var row=db.One("SELECT url,current_group_name,selected_map FROM profiles WHERE cast(id AS TEXT)=?",c.profileId);
                Require(SelectedNode(row,accountId,name),"客户端订阅或当前分组不匹配，请选中并连接 "+name+"。");
            }
            return c;
        }

        static string CheckedClientSockets(ClientSelection c,int[] remotePorts)
        {
            string line=EntryTable.Read(c.core,c.client,remotePorts,c.listener);
            switch(line)
            {
                case "waiting": throw new UserError("等待自由猫连接。本机混合端口 "+c.listener+" 尚未开始监听。");
                case "occupied": throw new UserError("混合端口 "+c.listener+" 已被其他程序占用，请检查自由猫的代理端口设置。");
                case "unmatched": throw new UserError("混合端口已打开，正在等待自由猫客户端与内核建立关联。");
            }
            Require(line.StartsWith("watching "),"无法确认自由猫连接状态。");
            return line.Substring(9);
        }

        static Dictionary<string,string> LiveEntries(ClientSelection c,int port)
        {
            string line=CheckedClientSockets(c,new[]{port});
            var found=new Dictionary<string,string>();
            foreach(string tuple in line.Split(new[]{','},StringSplitOptions.RemoveEmptyEntries))
            {
                string ip=tuple.Split(':')[2];
                if(ValidEntryIp(ip))found[tuple]=ip;
            }
            return found;
        }

        // A periodic check on another node can use the very same remote port.
        // Only count a new socket once per successful, independently triggered request.
        static string UniqueEntry(IEnumerable<HashSet<string>> rounds)
        {
            var winners=rounds.SelectMany(r=>r).GroupBy(ip=>ip).Where(g=>g.Count()>=2).ToArray();
            Require(winners.Length==1,"未能唯一确认入口。请暂停其他代理流量，核对节点并重新采集。");
            return winners[0].Key;
        }

        static string CaptureAddress(string accountId,string name,int port)
        {
            var c=SelectedClient(accountId,name);
            var rounds=new List<HashSet<string>>();
            for(int i=0;i<3;i++)
            {
                var before=LiveEntries(c,port);
                var hits=new HashSet<string>();
                var request=Task.Run(()=>{
                    try
                    {
                        var req=(HttpWebRequest)WebRequest.Create(HealthUrl);
                        req.Proxy=new WebProxy("127.0.0.1",c.listener);
                        req.KeepAlive=false;
                        req.AllowAutoRedirect=false;
                        req.Timeout=req.ReadWriteTimeout=6500;
                        req.ConnectionGroupName=Guid.NewGuid().ToString("N");
                        using(var response=(HttpWebResponse)req.GetResponse())
                            return response.StatusCode==HttpStatusCode.NoContent;
                    }
                    catch(WebException){return false;}
                });
                do
                {
                    foreach(var socket in LiveEntries(c,port))
                        if(!before.ContainsKey(socket.Key))hits.Add(socket.Value);
                }while(!request.Wait(60));
                if(request.Result)rounds.Add(hits);
                var current=SelectedClient(accountId,name);
                Require(c.core==current.core && c.client==current.client && c.listener==current.listener &&
                    c.profileId==current.profileId,"采集期间客户端发生切换，请重试。");
                if(rounds.Count==2 && rounds.All(r=>r.Count==1) && rounds[0].SetEquals(rounds[1]))break;
            }
            Require(rounds.Count>=2,"官方客户端未能完成两次 HTTPS 连通测试，请检查节点或网络后重试。");
            return UniqueEntry(rounds);
        }
    }
}
