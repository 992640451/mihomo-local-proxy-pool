using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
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
            internal string profileId,mode;
        }

        static string SelectedNode(JObject row,string accountId,string mode)
        {
            Require(row!=null && AccountKey((string)row["url"],true)==accountId,
                "自由猫当前订阅与目标节点不一致，请切换到对应订阅。");
            Require(mode!="direct","自由猫正在使用直连模式，请切换至规则或全局模式。");
            var map=Files.Parse((string)row["selected_map"]??"{}");
            // The client remembers the last open tab even across mode changes.
            string group=mode=="global"?"GLOBAL":(string)row["current_group_name"];
            if(mode=="rule" && (group=="GLOBAL" || String.IsNullOrEmpty(group)))
            {
                var groups=map.Properties().Where(p=>p.Name!="GLOBAL").ToArray();
                Require(groups.Length==1,"请在自由猫中打开目标节点所在的规则分组。");
                group=groups[0].Name;
            }
            var seen=new HashSet<string>();
            while(!String.IsNullOrEmpty(group) && seen.Add(group))
            {
                string selected=(string)map[group];
                if(String.IsNullOrWhiteSpace(selected))break;
                if(map.Property(selected)==null)return selected;
                group=selected;
            }
            throw new UserError("无法确认自由猫所选节点，请在当前模式下直接选择目标节点。");
        }

        static ClientSelection SelectedClient(string accountId,string name)
        {
            var file=ClientDatabase();
            Require(file!=null,"未找到自由猫客户端。请打开客户端并连接目标节点。");
            var value=Files.Read(Path.Combine(Path.GetDirectoryName(file),"shared_preferences.json"))["flutter.config"];
            var config=value as JObject ?? Files.Parse((string)value);
            var c=new ClientSelection{core=SingleProcess("ziyoumaoCore"),client=SingleProcess("ziyoumao"),
                listener=(int?)config.SelectToken("patchClashConfig.mixed-port")??0,profileId=(string)config["currentProfileId"],
                mode=((string)config.SelectToken("patchClashConfig.mode")??"").ToLowerInvariant()};
            Require(c.core>0 && c.client>0 && c.listener>0 && c.listener<=65535,
                "请只运行一个自由猫客户端，并开启本地混合代理端口。");
            using(var db=new Database(file))
            {
                var row=db.One("SELECT url,current_group_name,selected_map FROM profiles WHERE cast(id AS TEXT)=?",c.profileId);
                string selected=SelectedNode(row,accountId,c.mode);
                Require(Comparable(selected)==Comparable(name),"自由猫当前选择了 "+selected+"。请切换到 "+name+"。");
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

        static HashSet<string> RequestAddresses(Dictionary<string,string> before,Dictionary<string,string> connected,
            Dictionary<string,string> responding,Dictionary<string,string> closed)
        {
            // Match the full socket tuple before deduplicating by address. Other
            // traffic can keep using the very same IP after our tunnel closes.
            var addresses=new HashSet<string>();
            foreach(var pair in connected)
                if(!before.ContainsKey(pair.Key) && responding.ContainsKey(pair.Key) && !closed.ContainsKey(pair.Key))
                    addresses.Add(pair.Value);
            return addresses;
        }

        internal const int MaxCaptureAttempts=10;

        // Some entries stall while others answer in well under a second.
        // Reserve two full timeouts for slower links within the same time budget.
        static int CaptureTimeout(int attempt)
        {
            return attempt<=MaxCaptureAttempts-2?2500:6500;
        }

        static HashSet<string> CaptureRound(ClientSelection client,int port,int timeoutMs)
        {
            var target=new Uri(HealthUrl);
            var before=LiveEntries(client,port);
            Dictionary<string,string> connected,responding;
            using(var socket=new TcpClient(AddressFamily.InterNetwork))
            using(var timeout=new Timer(_=>socket.Close(),null,timeoutMs,Timeout.Infinite))
            {
                try
                {
                    socket.Connect(IPAddress.Loopback,client.listener);
                    var stream=socket.GetStream();
                    if(!HttpTunnel(stream,target.Host))return null;
                    using(var tls=new SslStream(stream,false))
                    {
                        tls.AuthenticateAsClient(target.Host);
                        connected=LiveEntries(client,port);
                        // Keep the tunnel open until we take the second snapshot.
                        var request=Encoding.ASCII.GetBytes("GET "+target.PathAndQuery+" HTTP/1.1\r\nHost: "+target.Host+"\r\nConnection: keep-alive\r\n\r\n");
                        tls.Write(request,0,request.Length);
                        if(!HttpStatus(tls,"204"))return null;
                        responding=LiveEntries(client,port);
                    }
                }
                catch(IOException){return null;}
                catch(SocketException){return null;}
                catch(AuthenticationException){return null;}
                catch(ObjectDisposedException){return null;}
                catch(InvalidDataException){return null;}
            }
            // Allow the local core to process our close before reading the table.
            Thread.Sleep(100);
            return RequestAddresses(before,connected,responding,LiveEntries(client,port));
        }

        // A client speed test can open other connections on the same port.
        // A round with multiple addresses cannot confirm any of them.
        static string[] RepeatedEntries(IEnumerable<HashSet<string>> rounds)
        {
            return rounds.Where(r=>r.Count==1).Select(r=>r.Single()).GroupBy(ip=>ip)
                .Where(g=>g.Count()>=2).Select(g=>g.Key).ToArray();
        }

        static string UniqueEntry(IList<HashSet<string>> rounds,int port)
        {
            Require(rounds.Count>=2,"自由猫仅完成 "+rounds.Count+" 次 HTTPS 测试，需要至少两次 HTTPS 测试成功。请检查节点连通性后重试。");
            var winners=RepeatedEntries(rounds);
            if(winners.Length==1)return winners[0];
            int observed=rounds.Count(r=>r.Count>0);
            Require(observed>0,rounds.Count+" 次 HTTPS 测试成功，但未能在节点端口 "+port+" 匹配到随测试建立和关闭的公网 IPv4 连接。请核对分组和订阅后重试。");
            Require(observed>=2,"仅有 1 次测试检测到节点端口 "+port+" 的新连接。请保持自由猫连接，重新采集。");
            Require(!rounds.Any(r=>r.Count>1),"自由猫在同一轮测试中连接了多个入口，可能正在测速或并发连接。请等待测速结束后重试。");
            throw new UserError("各次测试检测到的入口地址不同，未能确认唯一入口。节点可能轮换入口，请重新采集。");
        }

        static bool CaptureComplete(int attempts,IList<HashSet<string>> rounds)
        {
            if(RepeatedEntries(rounds).Length>0)return true;
            // Keep trying after early timeouts while two confirmations are possible.
            if(rounds.Count>=3 && rounds.All(r=>r.Count==0))return true;
            int remaining=MaxCaptureAttempts-attempts;
            return remaining<=0 || (remaining==1 && !rounds.Any(r=>r.Count==1));
        }

        static string CaptureAddress(string accountId,string name,int port)
        {
            var c=SelectedClient(accountId,name);
            var rounds=new List<HashSet<string>>();
            for(int attempt=1;;attempt++)
            {
                var hits=CaptureRound(c,port,CaptureTimeout(attempt));
                if(hits!=null)rounds.Add(hits);
                var current=SelectedClient(accountId,name);
                Require(c.core==current.core && c.client==current.client && c.listener==current.listener &&
                    c.profileId==current.profileId && c.mode==current.mode,"采集期间客户端或代理模式发生切换，请重试。");
                if(CaptureComplete(attempt,rounds))break;
            }
            return UniqueEntry(rounds,port);
        }
    }
}
