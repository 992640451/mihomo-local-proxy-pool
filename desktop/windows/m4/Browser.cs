using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        Database Roxy { get { return databases["browser-integrations"]; } }
        readonly Dictionary<int,JObject> bindings=new Dictionary<int,JObject>();
        readonly HashSet<int> running=new HashSet<int>();
        readonly HashSet<int> observedWindows=new HashSet<int>();
        string browserKey;
        void LoadBrowser()
        {
            var config=Roxy.One("SELECT * FROM roxy_config");
            if(config!=null)
            {
                view.apiPort=(int)config["api_port"];
                browserKey=box.Open((string)config["api_key_encrypted"]);
                view.configured=true;
            }
            bindings.Clear();
            foreach(var binding in Roxy.Query("SELECT * FROM roxy_bindings")) bindings.Add((int)binding["port"],binding);
        }
        JToken RoxyCall(string route,object data=null)
        {
            Require(!String.IsNullOrEmpty(browserKey),"请先连接 Roxy。");
            var result=Request("http://127.0.0.1:"+view.apiPort+"/browser/"+route,data==null?5000:30000,"token",browserKey,data);
            Require((string)result["code"]=="0","Roxy 请求失败，请检查密钥和参数。");
            return result["data"];
        }
        IEnumerable<JToken> Pages(string route)
        {
            for(int page=1;page<=20;page++)
            {
                var rows=RoxyCall(route+"page_index="+page+"&page_size=100")["rows"] as JArray;
                Require(rows!=null,"Roxy 返回的列表不正确。");
                foreach(var row in rows) yield return row;
                if(rows.Count<100) break;
            }
        }
        void Teams()
        {
            var list=new List<Team>();
            foreach(var row in Pages("workspace?"))
            {
                string id=(string)(row["workspaceId"] ?? row["id"]);
                string name=(string)(row["workspaceName"] ?? row["name"]) ?? id;
                var projects=row["project_details"] as JArray;
                if(projects==null || projects.Count==0) list.Add(new Team{workspaceId=id,workspaceName=name});
                else foreach(var project in projects) list.Add(new Team {workspaceId=id,workspaceName=name,
                    projectId=(string)(project["projectId"] ?? project["id"]),projectName=(string)(project["projectName"] ?? project["name"])});
            }
            view.workspaces=list.ToArray();
            view.windows=new BrowserWindow[0];
        }
        bool IsOpen(string id)
        {
            var list=RoxyCall("connection_info?dirIds="+Uri.EscapeDataString(id)) as JArray;
            Require(list!=null,"无法确认 Roxy 窗口状态。");
            return list.Any(row=>(string)row["dirId"]==id);
        }
        void CheckWindows()
        {
            foreach(int port in running.ToArray())
            {
                if(!sessions.ContainsKey(port)) running.Remove(port);
                else if(IsOpen((string)bindings[port]["dir_id"])) observedWindows.Add(port);
                else if(observedWindows.Contains(port)) End(port,sessions[port].sessionId);
            }
        }
        void Browser(JObject input,int port,string id)
        {
            string workspace=(string)input["workspaceId"];
            switch((string)input["action"])
            {
                case "roxyConnect":
                    Require(sessions.Count==0,"请先结束会话。");
                    int old=view.apiPort, number=(int)input["apiPort"];
                    string previous=browserKey, key=((string)input["apiKey"] ?? "").Trim();
                    Require(number>0 && number<=65535 && (number==old || key.Length>0),"请检查本机端口和密钥。");
                    view.apiPort=number;
                    if(key.Length>0) browserKey=key;
                    try
                    {
                        Teams();
                        Roxy.Query("INSERT OR REPLACE INTO roxy_config VALUES(1,?,?,?,?)",number,box.Seal(browserKey),Files.Now,Files.Now);
                        view.configured=true;
                    }
                    catch { browserKey=previous; view.apiPort=old; throw; }
                    break;
                case "teams": Teams(); break;
                case "windows":
                    string query="list_v3?workspaceId="+Uri.EscapeDataString(workspace)+"&";
                    if(!String.IsNullOrEmpty((string)input["projectId"])) query+="projectIds="+Uri.EscapeDataString((string)input["projectId"])+"&";
                    view.windows=Pages(query).Select(row=>new BrowserWindow{workspaceId=workspace,dirId=(string)row["dirId"],
                        windowName=(string)(row["windowName"] ?? row["dirId"])}).ToArray();
                    break;
                case "bind":
                    var window=view.windows.Single(w=>w.workspaceId==workspace && w.dirId==id);
                    Require(!sessions.ContainsKey(port) && (string)ports[port]["strategy"]==Rotation && !bindings.ContainsKey(port),"请使用未绑定的会话池。");
                    Roxy.Query("INSERT INTO roxy_bindings VALUES(?,?,NULL,?,?,NULL,?,?,?)",
                        port,workspace,id,window.windowName,(bool)input["syncProxy"],Files.Now,Files.Now);
                    LoadBrowser(); break;
                case "unbind":
                    Require(!sessions.ContainsKey(port),"请先结束会话。");
                    Roxy.Query("DELETE FROM roxy_bindings WHERE port=?",port);
                    LoadBrowser(); break;
                case "openBrowser":
                    var binding=bindings[port];
                    string dirId=(string)binding["dir_id"], workspaceId=(string)binding["workspace_id"];
                    Require(!IsOpen(dirId),"请先关闭已有的 Roxy 窗口。");
                    Begin(port,Guid.NewGuid().ToString(),dirId);
                    try
                    {
                        if((int)binding["sync_proxy"]==1)
                            RoxyCall("mdf",new {dirId,workspaceId,proxyInfo=new {moduleId="0",proxyMethod="custom",ipType="IPV4",
                                proxyCategory=(string)ports[port]["protocol"]=="SOCKS5"?"SOCKS5":"HTTP",host="127.0.0.1",port=port.ToString()}});
                    }
                    catch { End(port,sessions[port].sessionId); throw; }
                    // A lost response cannot confirm whether the browser started.
                    running.Add(port);
                    RoxyCall("open",new {dirId,workspaceId,args=new string[0],forceOpen=false,headless=false});
                    if(IsOpen(dirId)) observedWindows.Add(port);
                    break;
            }
        }
    }
}
