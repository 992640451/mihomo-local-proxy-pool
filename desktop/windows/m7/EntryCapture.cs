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

        static HashSet<string> NewEntryAddresses(Dictionary<string,string> before,Dictionary<string,string> connected)
        {
            return new HashSet<string>(connected.Where(pair=>!before.ContainsKey(pair.Key)).Select(pair=>pair.Value));
        }

        // Sample while the authenticated tunnel is open. Polling during the dial
        // can include losing parallel connections or miss a fast 204 entirely.
        static HashSet<string> CaptureRound(ClientSelection client,int port)
        {
            var target=new Uri(HealthUrl);
            var before=LiveEntries(client,port);
            using(var socket=new TcpClient(AddressFamily.InterNetwork))
            using(var timeout=new Timer(_=>socket.Close(),null,6500,Timeout.Infinite))
            {
                try
                {
                    socket.Connect(IPAddress.Loopback,client.listener);
                    var stream=socket.GetStream();
                    if(!HttpTunnel(stream,target.Host))return null;
                    using(var tls=new SslStream(stream,false))
                    {
                        tls.AuthenticateAsClient(target.Host);
                        var connected=LiveEntries(client,port);
                        var request=Encoding.ASCII.GetBytes("GET "+target.PathAndQuery+" HTTP/1.1\r\nHost: "+target.Host+"\r\nConnection: close\r\n\r\n");
                        tls.Write(request,0,request.Length);
                        if(!HttpStatus(tls,"204"))return null;
                        return NewEntryAddresses(before,connected);
                    }
                }
                catch(IOException){return null;}
                catch(SocketException){return null;}
                catch(AuthenticationException){return null;}
                catch(ObjectDisposedException){return null;}
                catch(InvalidDataException){return null;}
            }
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
            Require(rounds.Count>=2,"官方客户端未能完成两次 HTTPS 连通测试，请检查节点或网络后重试。");
            var winners=RepeatedEntries(rounds);
            if(winners.Length==1)return winners[0];
            int observed=rounds.Count(r=>r.Count>0);
            Require(observed>0,rounds.Count+" 次 HTTPS 测试成功，但自由猫在节点端口 "+port+" 没有新建公网 IPv4 连接。请确认测试流量经过所选节点，并核对两端订阅是否一致。");
            Require(observed>=2,"仅有 1 次测试检测到节点端口 "+port+" 的新连接。请保持自由猫连接，重新采集。");
            Require(!rounds.Any(r=>r.Count>1),"自由猫在同一轮测试中连接了多个入口，可能正在测速或并发连接。请等待测速结束后重试。");
            throw new UserError("各次测试检测到的入口地址不同，未能确认唯一入口。节点可能轮换入口，请重新采集。");
        }

        static string CaptureAddress(string accountId,string name,int port)
        {
            var c=SelectedClient(accountId,name);
            var rounds=new List<HashSet<string>>();
            for(int i=0;i<5;i++)
            {
                var hits=CaptureRound(c,port);
                if(hits!=null)rounds.Add(hits);
                var current=SelectedClient(accountId,name);
                Require(c.core==current.core && c.client==current.client && c.listener==current.listener &&
                    c.profileId==current.profileId,"采集期间客户端发生切换，请重试。");
                if(RepeatedEntries(rounds).Length>0)break;
                // Extend only if HTTPS works and we saw potential entries.
                if(i>=2 && (rounds.Count<2 || rounds.All(r=>r.Count==0)))break;
            }
            return UniqueEntry(rounds,port);
        }
    }
}
