using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Diagnostics;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

internal static class Cli
{
    static string Secret(string name)
    {
        string file=Environment.GetEnvironmentVariable(name+"_FILE");
        if(String.IsNullOrEmpty(file)) return Environment.GetEnvironmentVariable(name);
        if(new FileInfo(file).Length>4096) throw new InvalidDataException();
        return File.ReadAllText(file).TrimEnd('\r','\n');
    }
    static JObject Call(string path,object body=null,string roxy=null)
    {
        var uri=new Uri((roxy ?? "http://127.0.0.1:29780/api/v1")+path);
        if(!uri.IsLoopback || uri.UserInfo!="" || uri.Scheme!="http") throw new InvalidDataException();
        var req=(HttpWebRequest)WebRequest.Create(uri);
        req.Proxy=null;
        req.AllowAutoRedirect=false;
        req.Timeout=100000;
        if(roxy==null) req.Headers["Authorization"]="Bearer "+Secret("PPM_API_TOKEN");
        else req.Headers["token"]=Secret("ROXY_API_KEY");
        if(body!=null)
        {
            req.Method="POST";
            req.ContentType="application/json";
            var bytes=Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(body));
            req.ContentLength=bytes.Length;
            using(var output=req.GetRequestStream()) output.Write(bytes,0,bytes.Length);
        }
        using(var response=req.GetResponse())
        using(var reader=new StreamReader(response.GetResponseStream()))
        {
            var result=JObject.Parse(reader.ReadToEnd());
            if(roxy!=null && (int)result["code"]!=0) throw new IOException();
            return result;
        }
    }
    static void Save(string file,JToken data)
    {
        using(var stream=new FileStream(file,FileMode.CreateNew,FileAccess.Write))
        using(var writer=new StreamWriter(stream)) writer.Write(data.ToString());
    }
    static string Quote(string s)
    {
        return "\""+System.Text.RegularExpressions.Regex.Replace(s,@"(\\*)(""|$)",m=>m.Groups[1].Value+m.Groups[1].Value+(m.Groups[2].Value==""?"":"\\\""))+"\"";
    }
    static JObject Launch(JObject spec)
    {
        int port=(int)spec["port"];
        string prefix="/ports/"+port;
        string profileId=(string)spec["profileId"];
        var browser=spec["browser"];
        bool roxy=(string)browser["type"]=="roxy";
        string url=(string)browser["apiUrl"] ?? "http://127.0.0.1:50000";
        string dirId=(string)browser["dirId"];
        Func<bool> active=()=>Call("/browser/connection_info?dirIds="+Uri.EscapeDataString(dirId),null,url)["data"].Any(x=>(string)x["dirId"]==dirId);
        if(String.IsNullOrEmpty(profileId) || (roxy ? active() : (string)browser["type"]!="command" ||
            (string)browser["lifecycle"]!="process" || !Path.IsPathRooted((string)browser["executable"]))) throw new InvalidDataException();
        var session=Call(prefix+"/sessions",new {profileId,launchId=Guid.NewGuid().ToString()})["session"];
        if((string)session["state"]!="active") throw new IOException();
        if(roxy)
        {
            Call("/browser/open",new {workspaceId=(string)browser["workspaceId"],dirId,forceOpen=false},url);
            int i=0;
            while(!active()) { if(++i>=30) throw new IOException(); Thread.Sleep(1000); }
            while(active()) Thread.Sleep(1000);
        }
        else
        {
            var info=new ProcessStartInfo((string)browser["executable"],String.Join(" ",browser["args"].Values<string>().Select(Quote))){
                UseShellExecute=false,CreateNoWindow=true};
            foreach(string name in new[]{"PPM_API_TOKEN","ROXY_API_KEY","PPM_BACKUP_PASSWORD"})
            {info.EnvironmentVariables.Remove(name);info.EnvironmentVariables.Remove(name+"_FILE");}
            using(var child=Process.Start(info)) child.WaitForExit();
        }
        return Call(prefix+"/sessions/"+(string)session["sessionId"]+"/end",new {});
    }
    static int Main(string[] args)
    {
        Console.OutputEncoding=new UTF8Encoding(false);
        try
        {
            JObject result;
            if(args.Length==0 || args[0]=="--help")
            {
                Console.WriteLine("ppm doctor | ports list|session|start|end | subscriptions refresh <id|--all> | backup <file> | restore <file> [--plan file] [--apply] | launch <file>");
                return 0;
            }
            string command=args[0];
            if(command=="doctor") result=Call("/diagnostics");
            else if(command=="ports")
            {
                if(args[1]=="list") result=Call("/ports");
                else
                {
                    string p="/ports/"+Int32.Parse(args[2]);
                    if(args[1]=="session") result=Call(p+"/session");
                    else if(args[1]=="start") result=Call(p+"/sessions",new {launchId=args[3],profileId=args.Length>4?args[4]:""});
                    else if(args[1]=="end") result=Call(p+"/sessions/"+Uri.EscapeDataString(args[3])+"/end",new {});
                    else throw new InvalidDataException();
                }
            }
            else if(command=="launch") result=Launch(JObject.Parse(File.ReadAllText(args[1])));
            else if(command=="subscriptions" && args[1]=="refresh")
                result=Call(args[2]=="--all"?"/subscriptions/refresh-all":"/subscriptions/"+Uri.EscapeDataString(args[2])+"/refresh",new {});
            else if(command=="backup")
            {
                var package=Call("/config/export",new {password=Secret("PPM_BACKUP_PASSWORD")});
                Save(args[1],package);
                result=(JObject)package["summary"];
            }
            else if(command=="restore")
            {
                int index=Array.IndexOf(args,"--plan");
                string plan=index<0?null:args[index+1];
                bool apply=args.Contains("--apply");
                if(apply && (plan==null || args.Contains("--dry-run"))) throw new InvalidDataException();
                result=Call(apply?"/config/apply":"/config/plan",new {password=Secret("PPM_BACKUP_PASSWORD"),
                    recoveryPackage=JObject.Parse(File.ReadAllText(args[1])),planToken=apply?(string)JObject.Parse(File.ReadAllText(plan))["planToken"]:null});
                if(!apply && plan!=null) Save(plan,result);
            }
            else throw new InvalidDataException();
            Console.WriteLine(result.ToString(Formatting.None));
            if((bool?)result["canApply"]==false || (command=="doctor" && (string)result["status"]!="ok") ||
                (result["results"]!=null && result["results"].Any(r=>(bool?)r["ok"]==false))) return 2;
            return 0;
        }
        catch {Console.Error.WriteLine("操作失败，请检查参数、文件、会话和本机 API 权限。");return 1;}
    }
}
