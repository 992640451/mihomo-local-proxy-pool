using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        TcpListener api;
        readonly SemaphoreSlim clients=new SemaphoreSlim(8);
        Database Access { get { return databases["api-tokens"]; } }

        Token[] Tokens(bool includeInactive=false)
        {
            return Access.Query(@"SELECT id,name,scopes,expires_at,last_used_at,revoked_at FROM api_tokens
                WHERE credential_version=? AND (?=1 OR (revoked_at IS NULL AND expires_at>?))
                ORDER BY created_at DESC",credential,includeInactive?1:0,Files.Now).Select(row=>new Token {
#if M7
                    lastUsedAt=(long?)row["last_used_at"]??0,revokedAt=(long?)row["revoked_at"]??0,
#endif
                    id=(string)row["id"],name=(string)row["name"],expiresAt=(long)row["expires_at"],
                    scopes=JArray.Parse((string)row["scopes"]).ToObject<string[]>()
                }).ToArray();
        }
        void ManageToken(JObject command)
        {
            if ((string)command["action"]=="revoke")
            {
                Access.Query("UPDATE api_tokens SET revoked_at=? WHERE id=?",Files.Now,(string)command["id"]);
                return;
            }
            string name=((string)command["name"] ?? "").Trim();
            int days=(int?)command["expiresInDays"] ?? 90;
            var scopes=command["scopes"].Values<string>().Concat(new[]{"read"}).Distinct().OrderBy(v=>v).ToArray();
            Require(name.Length>0 && name.Length<=80 && !name.Any(Char.IsControl) && days>0 && days<=365 &&
                scopes.All(s=>s=="read" || s=="ports:write" || s=="subscriptions:write") && Tokens().Length<100,"请检查令牌名称、权限、数量和有效期。");
            var key="ppm_"+SecretBox.Token();
            Access.Query("INSERT INTO api_tokens VALUES(?,?,?,?,?,?,?,NULL,NULL)",Guid.NewGuid().ToString(),SecretBox.Hex(key),
                name,Files.Json(scopes),credential,Files.Now,Files.Now+days*86400000L);
            view.once=key;
        }

        void SetApi(bool enable)
        {
            if(!enable)
            {
                if(api!=null) api.Stop();
                api=null;
                return;
            }
            if(api!=null) return;
            CheckFree(29780,false);
            var listener=new TcpListener(IPAddress.Loopback,29780);
            listener.ExclusiveAddressUse=true;
            listener.Start(16);
            api=listener;
            view.apiError="";
            Accept(listener);
        }
        async void Accept(TcpListener listener)
        {
            try
            {
                while(true)
                {
                    var socket=await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    if(!clients.Wait(0)) { socket.Close(); continue; }
                    ThreadPool.QueueUserWorkItem(_=>{
                        try { using(socket) Handle(socket,listener); }
                        catch(IOException) {} catch(SocketException) {} catch(ObjectDisposedException) {}
                        finally { clients.Release(); }
                    });
                }
            }
            catch(ObjectDisposedException) {} catch(SocketException) {} catch(InvalidOperationException) {}
        }

        // No HTTP.sys URL reservation or administrator rights. One framed request
        // per connection. Fail closed on ambiguous lengths, origins or credentials.
        static void Reply(NetworkStream stream,int code,object value)
        {
            if(code>=400) value=new {error=new {code="HTTP_"+code,message=value,requestId=Guid.NewGuid().ToString()}};
            var bytes=code==204 ? new byte[0] : Encoding.UTF8.GetBytes(Files.Json(value));
            var header=Encoding.ASCII.GetBytes("HTTP/1.1 "+code+(code<400?" OK":" Error")+
                "\r\nContent-Type: application/json; charset=utf-8\r\nCache-Control: no-store\r\nConnection: close\r\nContent-Length: "+bytes.Length+"\r\n\r\n");
            stream.Write(header,0,header.Length);
            stream.Write(bytes,0,bytes.Length);
        }
        void Handle(TcpClient socket,TcpListener listener)
        {
            socket.SendTimeout=socket.ReceiveTimeout=5000;
            var stream=socket.GetStream();
            using(var timeout=new Timer(_=>socket.Close(),null,10000,Timeout.Infinite))
            try
            {
                var buffer=new byte[16384];
                int n=0;
                while(true)
                {
                    int b=stream.ReadByte();
                    if(b<0 || n==buffer.Length) return;
                    buffer[n++]=(byte)b;
                    if(n>=4 && b==10 && buffer[n-2]==13 && buffer[n-3]==10 && buffer[n-4]==13) break;
                }
                var lines=Encoding.ASCII.GetString(buffer,0,n-4).Split(new[]{"\r\n"},StringSplitOptions.None);
                var request=lines[0].Split(' ');
                var headers=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(var line in lines.Skip(1))
                {
                    int i=line.IndexOf(':');
                    headers.Add(line.Substring(0,i).Trim(),line.Substring(i+1).Trim());
                }
                if(request.Length!=3 || !request[1].StartsWith("/api/v1/",StringComparison.Ordinal) ||
                    headers.ContainsKey("Origin") || headers.ContainsKey("Cookie") || headers.ContainsKey("Transfer-Encoding") ||
                    !new[]{"127.0.0.1:29780","localhost:29780"}.Contains(headers["Host"]))
                { Reply(stream,403,"仅接受本机自动化请求。"); return; }
                string auth;
                if(!headers.TryGetValue("Authorization",out auth) || !Regex.IsMatch(auth,@"^Bearer ppm_[A-Za-z0-9_-]{43}$",RegexOptions.IgnoreCase))
                { Reply(stream,401,"需要令牌。"); return; }
                int length=headers.ContainsKey("Content-Length") ? Int32.Parse(headers["Content-Length"]) : 0;
                Require(length>=0 && length<=34*1024*1024,"请求过大。");
                if(headers.ContainsKey("Expect"))
                {
                    var go=Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(go,0,go.Length);
                }
                var body=new byte[length];
                for(int offset=0;offset<length;)
                {
                    int read=stream.Read(body,offset,length-offset);
                    if(read==0) return;
                    offset+=read;
                }
                timeout.Change(90000,Timeout.Infinite);
                string path=request[1].Substring(8).Split('?')[0].TrimEnd('/');
                int code=200;
                object output;
                lock(gate)
                {
                    if(closed || api!=listener) return;
                    var row=Access.One("SELECT * FROM api_tokens WHERE digest=? AND revoked_at IS NULL AND credential_version=? AND expires_at>?",
                        SecretBox.Hex(auth.Substring(7)),credential,Files.Now);
                    if(row==null) { Reply(stream,401,"令牌无效。"); return; }
                    var scopes=JArray.Parse((string)row["scopes"]).Values<string>().ToArray();
                    if(request[0]!="GET" && (path.StartsWith("config/") ?
                        !(scopes.Contains("ports:write") && scopes.Contains("subscriptions:write")) :
                        !scopes.Contains(path.Split('/')[0]+":write")))
                    { Reply(stream,403,"令牌权限不足。"); return; }
                    if(request[0]=="DELETE" && path.StartsWith("subscriptions/") && !scopes.Contains("ports:write"))
                    {
                        var ids=SubscriptionNodeIds(path.Substring("subscriptions/".Length));
                        if(Pools().Any(pool=>pool.ids.Any(ids.Contains)))
                        { Reply(stream,403,"清理代理池需要 ports:write 权限。"); return; }
                    }
                    Access.Query("UPDATE api_tokens SET last_used_at=? WHERE id=?",Files.Now,(string)row["id"]);
                    var input=length==0?new JObject():Files.Parse(Encoding.UTF8.GetString(body));
                    bool success=false;
                    try { output=Route(request[0],path,input,ref code); success=code<400; }
                    finally
                    {
                        if(request[0]!="GET")
                        {
                            // Record only a fixed operation category. Neither raw
                            // URLs nor request bodies belong in the audit trail.
                            var area=path.Split('/')[0];
                            if(new[]{"config","ports","subscriptions"}.Contains(area))
#if M6
                                WriteEvent("api:"+row["id"],"desktop."+area,"本地自动化操作",success);
#else
                                try
                                {
                                    databases["audit"].Query(@"INSERT INTO audit_events(event_id,created_at,actor,action,outcome,message)
                                        VALUES(?,?,?,?,?,?)",Guid.NewGuid().ToString(),Files.Now,"api:"+row["id"],"desktop."+area,
                                        success?"success":"failure","本地自动化操作");
                                }
                                catch(IOException) { view.error="审计写入失败，请检查磁盘。"; }
#endif
                        }
                    }
                }
                Reply(stream,code,output);
            }
            catch(Exception e) { Reply(stream,e is UserError?409:400,Error(e)); }
        }

        JArray PublicPorts()
        {
            return new JArray(ports.Select(p=>{
                var row=(JObject)p.Value.DeepClone();
                row["port"]=p.Key;
                row["listen"]="127.0.0.1";
                return row;
            }));
        }
        JObject PublicSub(Subscription s)
        {
#if M6
            var row=Subs.One("SELECT last_attempt_at,created_at,updated_at FROM subscriptions WHERE id=?",s.id);
            return JObject.FromObject(new {s.id,s.name,s.enabled,nodeCount=s.count,sourceType=s.remote?"url":"inline",url=(string)null,
                s.priority,refreshIntervalSeconds=s.intervalSeconds,lastSuccessAt=s.updated==0?null:(long?)s.updated,
                lastError=s.failed?"刷新失败":null,lastAttemptAt=row["last_attempt_at"],createdAt=row["created_at"],updatedAt=row["updated_at"]});
#else
            return JObject.FromObject(new {s.id,s.name,s.enabled,nodeCount=s.count,sourceType=s.remote?"url":"inline",lastSuccessAt=s.updated});
#endif
        }
        object Route(string method,string path,JObject input,ref int code)
        {
            string[] parts=path.Split('/');
            switch(method+" "+path)
            {
                case "GET openapi.json": return Files.Parse(Files.Resource("openapi.json"));
#if M6
                case "GET runtime": return new {appVersion=Version,totalNodes=view.nodes.Length,platform="win32",
                    startedAt=started,processUptimeSeconds=Math.Max(0,(Files.Now-started)/1000),
                    providerCount=view.subscriptions.Count(s=>s.enabled),countryCount=view.nodes.Select(RegionFor).Distinct().Count(),
                    core=new {version=view.version,running=CoreAlive()}};
#else
                case "GET runtime": return new {appVersion=Version,totalNodes=view.nodes.Length,core=new {version=view.version,running=CoreAlive()}};
#endif
                case "GET diagnostics":
                    Diagnose();
#if M6
                    return new {status=view.checks.All(c=>c.status=="ok")?"ok":"error",checkedAt=Files.Now,
                        errors=view.checks.Count(c=>c.status=="error"),warnings=0,checks=view.checks.Select(c=>new {c.name,c.status,durationMs=0}).ToArray()};
#else
                    return new {status=view.checks.All(c=>c.status=="ok")?"ok":"error",checks=view.checks.Select(c=>new {c.name,c.status,durationMs=0})};
#endif
                case "GET ports": return new {ports=PublicPorts()};
#if M6
                case "GET subscriptions/catalog": return PublicCatalog();
#else
                case "GET subscriptions/catalog": return new {nodes=view.nodes,providers=view.subscriptions.Select(PublicSub).ToArray(),listeners=PublicPorts()};
#endif
                case "GET subscriptions": return new {mode="native",subscriptions=view.subscriptions.Select(PublicSub).ToArray()};
                case "POST subscriptions":
                    var prior=view.subscriptions.Select(s=>s.id).ToArray();
#if M6
                    string url=(string)input["url"],content=(string)input["content"];
                    if(url!=null)ValidateHealth(url);
                    Require(url!=null || !String.IsNullOrWhiteSpace(content),"请提供订阅地址或内容。");
                    var create=JObject.FromObject(new {action="import",name=(string)input["name"],source=url??""});
                    foreach(var key in new[]{"priority","refreshIntervalSeconds","enabled"})
                        if(input[key]!=null)create[key]=input[key];
                    Subscription(create,content);
#else
                    Subscription(JObject.FromObject(new {action="import",name=(string)input["name"],source=(string)(input["url"] ?? input["content"])}));
#endif
                    code=201;
                    return PublicSub(view.subscriptions.Single(s=>!prior.Contains(s.id)));
                case "POST subscriptions/refresh-all":
                    var results=new JArray();
                    foreach(var sub in view.subscriptions.Where(s=>s.enabled && s.remote))
                    {
                        try { Subscription(JObject.FromObject(new {action="refreshSubscription",sub.id})); results.Add(JObject.FromObject(new {sub.id,ok=true})); }
                        catch { results.Add(JObject.FromObject(new {sub.id,ok=false,error="刷新失败"})); }
                    }
                    return new {results};
                case "POST config/export": case "POST config/plan": case "POST config/apply":
                    return Recovery(parts[1],input);
            }
            if(parts[0]=="subscriptions" && parts.Length>=2)
            {
                string id=parts[1];
                string action=method=="DELETE" && parts.Length==2?"removeSubscription":method=="POST" && parts.Length==3 && parts[2]=="refresh"?
                    "refreshSubscription":method=="PATCH" && parts.Length==2?"patchSubscription":null;
                Require(action!=null,"请求无效。");
#if M6
                var command=JObject.FromObject(new {action,id});
                if(action=="patchSubscription")
                    foreach(var key in new[]{"name","url","enabled","priority","refreshIntervalSeconds","content"})
                        if(input[key]!=null && input[key].Type!=JTokenType.Null)command[key]=input[key];
                Subscription(command,(string)command["content"]);
#else
                input["action"]=action;
                input["id"]=id;
                Subscription(input);
#endif
                if(action=="removeSubscription") {code=204;return null;}
                return PublicSub(view.subscriptions.Single(s=>s.id==id));
            }
            int port;
            if(parts[0]=="ports" && parts.Length>=2 && Int32.TryParse(parts[1],out port))
            {
                Require(Allowed(port),"端口超出桌面版范围。");
                if(parts.Length==2 && (method=="PUT" || method=="DELETE"))
                {
                    bool delete=method=="DELETE";
                    if(delete && !ports.ContainsKey(port)) return new {port,removed=false};
                    var ids=input["nodeIds"] as JArray ?? new JArray((string)input["nodeId"] ?? "");
                    SavePool(JObject.FromObject(new {action=delete?"removePool":"savePool",edit=ports.ContainsKey(port),ids,
#if M6
                        alias=(string)input["alias"],
#endif
                        protocol=(string)input["protocol"] ?? "Mixed",strategy=(string)input["strategy"] ?? (ids.Count>1?"fallback":"select"),
                        enabled=(bool?)input["enabled"] ?? true,strategyOptions=input["strategyOptions"]}),port);
#if M6
                    if(delete) return new {port,removed=true,reloaded=true,reloadRequired=false};
                    var result=PublicPorts().Single(r=>(int)r["port"]==port);
                    result["reloaded"]=true;
                    result["reloadRequired"]=false;
                    return result;
#else
                    if(delete) return new {port,removed=true};
                    return PublicPorts().Single(r=>(int)r["port"]==port);
#endif
                }
                Require(ports.ContainsKey(port) && parts.Length>=3,"没有此端口。");
                if(parts.Length==3 && parts[2]=="status" && method=="GET") return PortStatus(port);
                if(parts.Length==3 && parts[2]=="verify" && method=="POST") return VerifyPort(port,(int?)input["attempts"] ?? 8);
                if(parts[2]=="sessions" && method=="POST" && parts.Length==3)
                {
                    string launch=(string)input["launchId"]??"";
                    Require(((string)input["profileId"]??"").Length<=256,"客户端编号太长。");
                    Require(Regex.IsMatch(launch,@"^[A-Za-z0-9][A-Za-z0-9_.:-]{7,127}$"),"启动编号无效。");
                    var prior=History.One("SELECT record FROM proxy_sessions WHERE port=? AND launch_id=?",port,launch);
                    if(prior==null) Begin(port,launch,(string)input["profileId"] ?? "");
                    else Require(sessions.ContainsKey(port) && sessions[port].launchId==launch,"该启动编号已结束。");
                }
                else if(parts[2]=="sessions" && method=="POST" && parts.Length==5 && parts[4]=="end") End(port,parts[3]);
                else Require(method=="GET" && parts[2]=="session" && parts.Length==3,"请求无效。");
                Lease lease;
                sessions.TryGetValue(port,out lease);
                var cursor=History.One("SELECT node_id FROM proxy_session_cursor WHERE port=?",port);
                return new {port,state=lease==null?"idle":lease.state,session=lease,lastNodeId=cursor==null?null:(string)cursor["node_id"]};
            }
            code=404;return "找不到接口。";
        }
    }
}
