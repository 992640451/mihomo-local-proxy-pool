using System;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        object PortStatus(int port)
        {
            var p=Pools().Single(x=>x.port==port);
#if M6
            return PublicStatus(p);
#else
            string id=null;
            if(p.enabled)
            {
                string active=(string)Controller("/proxies/PPM-"+port)["now"] ?? "";
                id=p.ids.FirstOrDefault(x=>"ppm-node-"+x==active);
            }
            return new {port,p.strategy,activeNodeId=id,activeNodeName=id==null?null:(string)raw[id]["name"],
                reachable=p.enabled && Listening(port),nodes=p.ids.Select(x=>new {nodeId=x,nodeName=(string)raw[x]["name"]}).ToArray()};
#endif
        }
        void Observe(string id)
        {
            if(!available.Contains(id)) return;
            int ms=Measure(id,HealthUrl,5000);
            var db=databases["observability"];
            db.Query("INSERT INTO observations(kind,target_id,created_at,attempts,successes,latency_ms,payload_json) VALUES('node',?,?,1,?,?,'{}')",
                id,Files.Now,ms>=0,ms>=0?(object)ms:null);
            db.Query("DELETE FROM observations WHERE id <= (SELECT id FROM observations ORDER BY id DESC LIMIT 1 OFFSET 20000)");
        }
        static byte[] ReadExact(Stream stream,int count)
        {
            byte[] data=new byte[count];
            for(int i=0;i<count;)
            {
                int n=stream.Read(data,i,count-i);
                if(n==0) throw new EndOfStreamException();
                i+=n;
            }
            return data;
        }
        static string Headers(Stream stream)
        {
            var data=new StringBuilder();
            while(data.Length<16384)
            {
                int b=stream.ReadByte();
                if(b<0) break;
                data.Append((char)b);
                if(b==10 && data.Length>=4 && data.ToString(data.Length-4,4)=="\r\n\r\n") return data.ToString();
            }
            throw new InvalidDataException();
        }
        static bool HttpStatus(Stream stream,string expected)
        {
            var parts=Headers(stream).Split('\n')[0].TrimEnd('\r').Split(' ');
            return parts.Length>=2 && (parts[0]=="HTTP/1.1" || parts[0]=="HTTP/1.0") && parts[1]==expected;
        }
        static bool HttpTunnel(Stream stream,string host)
        {
            var data=Encoding.ASCII.GetBytes("CONNECT "+host+":443 HTTP/1.1\r\nHost: "+host+":443\r\n\r\n");
            stream.Write(data,0,data.Length);
            return HttpStatus(stream,"200");
        }
        static void Tunnel(Stream stream,bool socks)
        {
            if(socks)
            {
                stream.Write(new byte[]{5,1,0},0,3);
                Require(ReadExact(stream,2).SequenceEqual(new byte[]{5,0}),"SOCKS 握手失败。");
                var request=new byte[]{5,1,0,3,8}.Concat(Encoding.ASCII.GetBytes("ipwho.is")).Concat(new byte[]{1,187}).ToArray();
                stream.Write(request,0,request.Length);
                var response=ReadExact(stream,4);
                Require(response[0]==5 && response[1]==0,"SOCKS 连接失败。");
                ReadExact(stream,2+(response[3]==1?4:response[3]==4?16:stream.ReadByte()));
            }
            else Require(HttpTunnel(stream,"ipwho.is"),"代理连接失败。");
        }
        JObject Probe(int port,bool retryTransport=false)
        {
            var p=Pools().FirstOrDefault(x=>x.port==port);
            Require(p!=null && p.enabled && (p.strategy!=Rotation || p.session=="active"),"请启用代理池并开始会话。");
#if M7
            probes[port]=new ProbeStatus{state="offline"};
#else
            probes.Remove(port);
#endif
#if M6
            Require(CanProbe(p) && CoreAlive() && EntryTable.Owns(process.Id,port),"端口不可用。");
            JObject result;
            try
            {
#if M7
                // Keep distribution samples independent. Only the interactive
                // connectivity check retries an interrupted transport.
                if(retryTransport)result=CheckExit(process.Id,port,p.protocol=="SOCKS5","ZZ");
                else
#endif
                    result=QueryExit(port,p.protocol=="SOCKS5");
            }
            catch(Exception error)
            {
                RecordObservation("port",port.ToString(),-1,null);
                TrimHistory();
#if M7
                if(p.ids.Any(id=>plans.Values.Any(plan=>plan.nodes.Any(n=>n.id==id))))
                {
                    string reason=error is UserError?error.Message:"出口请求未完成。";
                    probes[port].description=reason+"可使用「修复入口」检查节点。";
                    throw new UserError(probes[port].description);
                }
#endif
                throw;
            }
            RecordObservation("port",port.ToString(),(int)result["latencyMs"],result);
            TrimHistory();
#else
            var result=QueryExit(port,p.protocol=="SOCKS5");
#endif
            view.message=(string)result["country"]+" · "+(string)result["ip"]+" · "+result["latencyMs"]+" ms";
#if M7
            probes[port]=new ProbeStatus{state="online",description=view.message,code=(string)result["country_code"],detail=result["latencyMs"]+" ms"};
#else
            probes[port]=view.message;
#endif
            return result;
        }
        static JObject QueryExit(int port,bool socks,int timeoutMs=12000)
        {
            var watch=Stopwatch.StartNew();
            using(var socket=new TcpClient("127.0.0.1",port))
            using(var timeout=new System.Threading.Timer(_=>socket.Close(),null,timeoutMs,-1))
            {
                var stream=socket.GetStream();
                Tunnel(stream,socks);
                using(var tls=new SslStream(stream,false))
                {
                    tls.AuthenticateAsClient("ipwho.is");
                    var request=Encoding.ASCII.GetBytes("GET / HTTP/1.0\r\nHost: ipwho.is\r\nConnection: close\r\n\r\n");
                    tls.Write(request,0,request.Length);
                    Require(Headers(tls).Contains(" 200 "),"出口查询失败。");
                    using(var reader=new StreamReader(tls))
                    {
                        var result=Files.Parse(reader.ReadToEnd());
                        Require((bool?)result["success"]==true,"出口查询失败。");
                        result["latencyMs"]=watch.ElapsedMilliseconds;
                        return result;
                    }
                }
            }
        }
        object VerifyPort(int port,int attempts)
        {
            Require(attempts>=2 && attempts<=8,"验证次数须为 2–8。");
            var results=new JArray();
            for(int i=0;i<attempts;i++)
                try { results.Add(Probe(port)); } catch { results.Add(new JObject {{"success",false}}); }
            var ok=results.Where(r=>(bool?)r["success"]==true).ToArray();
#if M6
            var distribution=ok.GroupBy(r=>(string)r["ip"]).Select(g=>new {ip=g.Key,countryCode=g.First()["country_code"],
                country=g.First()["country"],region=g.First()["region"],city=g.First()["city"],count=g.Count(),
                averageLatencyMs=(int)Math.Round(g.Average(r=>(double)r["latencyMs"]))}).ToArray();
#if M7
            if(ok.Length>0 && ok.Length<attempts)probes[port]=new ProbeStatus{state="partial",
                detail=ok.Length+" / "+attempts,description="部分连接失败，成功 "+ok.Length+" / "+attempts};
#endif
            return new {port,attempts,successes=ok.Length,failures=attempts-ok.Length,results,uniqueExitCount=distribution.Length,distribution};
#else
            return new {attempts,successes=ok.Length,failures=attempts-ok.Length,results,uniqueExitCount=ok.Select(r=>(string)r["ip"]).Distinct().Count()};
#endif
        }
    }
}
