using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Diagnostics;
using System.Security.Cryptography;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        static JObject Capture()
        {
            string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Docker\Docker\resources\bin\docker.exe");
#if M7
            var start=new ProcessStartInfo(exe,LocalDocker+"exec -i proxy-port-manager node --input-type=module -"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8};
            start.EnvironmentVariables.Remove("DOCKER_CONTEXT");
            start.EnvironmentVariables.Remove("DOCKER_HOST");
            using(var proc=Process.Start(start))
#else
            using(var proc=Process.Start(new ProcessStartInfo(exe,"exec -i proxy-port-manager node --input-type=module -"){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8}))
#endif
            {
                var copy=proc.StandardOutput.ReadToEndAsync();
                proc.StandardInput.Write(Files.Resource("capture.txt"));
                proc.StandardInput.Close();
                if(!proc.WaitForExit(40000)) {proc.Kill(); throw new UserError("在线快照超时。");}
                Require(proc.ExitCode==0 && copy.Result.Length<=128*1024*1024,"在线副本不稳定或过大，已停止。");
                return Files.Parse(copy.Result);
            }
        }
        static void Rekey(Database db,string table,string column,SecretBox source,SecretBox target)
        {
            foreach(var row in db.Query("SELECT rowid AS rid,"+column+" AS value FROM "+table))
            {
                string value=source.Open((string)row["value"]);
                string replacement=target.Seal(value);
                Require(target.Open(replacement)==value,"重新加密验证失败。");
                db.Query("UPDATE "+table+" SET "+column+"=? WHERE rowid=?",replacement,(long)row["rid"]);
            }
        }

        // Only create a fresh candidate from a cold copy. No activation pointer,
        // API, device journal or external login is copied from the deployment.
        internal static int Stage(string source,string destination,string config,Dictionary<string,string> effective=null)
        {
            string temp=null;
            try
            {
                source=Path.GetFullPath(source);
                destination=Path.GetFullPath(destination);
                Require(!Directory.Exists(destination) && !File.Exists(destination),"目标已存在。");
                Layout.Plain(source);
                Layout.Plain(Path.GetDirectoryName(destination));
                var env=effective??new Dictionary<string,string>();
                if(effective==null)foreach(var line in File.ReadAllLines(config))
                {
                    int index=line.IndexOf('=');
                    if(index>0 && !line.TrimStart().StartsWith("#"))
                        env[line.Substring(0,index).Trim()]=line.Substring(index+1).Trim().Trim('"','\'');
                }
                Func<string,string> get=name=>env.ContainsKey(name)?env[name]:null;
                string master=get("SUBSCRIPTION_MASTER_KEY") ?? get("EMBEDDED_CORE_SECRET") ?? get("MIHOMO_CONTROLLER_SECRET");
                Require(!String.IsNullOrWhiteSpace(master) && master.Length>=16,"缺少原始密钥。");
                temp=Path.Combine(Path.GetDirectoryName(destination),"ppm-stage-"+Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(temp);
                string key=ReadKey(temp);
                var schema=Files.Parse(Files.Resource("schema.json"));
                foreach(string name in schema.Properties().Select(p=>p.Name+".sqlite").Concat(new[]{"embedded-core.json"}))
                {
                    string file=Path.Combine(source,name);
                    Layout.Plain(file);
                    File.Copy(file,Path.Combine(temp,name));
                    if(name.EndsWith(".sqlite") && File.Exists(file+"-wal"))
                    {
                        Layout.Plain(file+"-wal");
                        File.Copy(file+"-wal",Path.Combine(temp,name+"-wal"));
                    }
                }
                if(effective==null)foreach(string name in new[]{"devices.json","entry-observations.json","entry-sync.json","ziyoumao-hosts.json"})
                    if(File.Exists(Path.Combine(source,name))) File.Copy(Path.Combine(source,name),Path.Combine(temp,"source-"+name));
                var keys=new JObject {{"key",master},{"browserKey",get("BROWSER_INTEGRATION_MASTER_KEY") ?? master}};
                TransformCopy(temp,keys,key);
#if M7
                if(effective!=null)PrepareProfile(temp,source,key);
#endif
                File.Move(Path.Combine(temp,"embedded-core.json"),Path.Combine(temp,"source-embedded-core.json"));
                if(get("AUTH_USERNAME")!=null || get("AUTH_PASSWORD_SALT")!=null || get("AUTH_PASSWORD_SCRYPT")!=null)
                {
                    var login=new {username=get("AUTH_USERNAME"),passwordHash=get("AUTH_PASSWORD_SCRYPT"),
                        passwordSalt=get("AUTH_PASSWORD_SALT"),version=get("AUTH_SESSION_VERSION") ?? "1"};
                    Require(!String.IsNullOrEmpty(login.username) && !String.IsNullOrEmpty(login.passwordSalt) &&
                        System.Text.RegularExpressions.Regex.IsMatch(login.passwordHash ?? "","^[a-fA-F0-9]{128}$"),"账号信息不完整。");
                    Files.Save(Path.Combine(temp,"account.json"),new {@protected=new SecretBox(key).Seal(Files.Json(login))});
                }
                Directory.Move(temp,destination);
                temp=null;
                return 0;
            }
            catch { if(effective!=null)throw; return 1; }
            finally
            {
                if(temp!=null && Directory.Exists(temp))
                {
                    Layout.Plain(temp);
                    foreach(var file in Directory.GetFiles(temp)) File.Delete(file);
                    Directory.Delete(temp);
                }
            }
        }

        internal static string TransformCopy(string directory,JObject capture,string newKey=null)
        {
            var files=capture["output"];
            var schema=Files.Parse(Files.Resource("schema.json"));
            var names=schema.Properties().Select(p=>p.Name+".sqlite").Concat(new[]{"embedded-core.json"}).ToArray();
            if(newKey==null) foreach(string name in names)
            {
                byte[] data=Convert.FromBase64String((string)files[name]["data"]);
                using(var sha=SHA256.Create())
                    Require(BitConverter.ToString(sha.ComputeHash(data)).Replace("-","").ToLowerInvariant()==(string)files[name]["sha"],"原始副本摘要不一致。");
                using(var output=new FileStream(Path.Combine(directory,name),FileMode.CreateNew)) output.Write(data,0,data.Length);
            }
            var source=Files.Read(Path.Combine(directory,"embedded-core.json"));
#if M7
            NormalizeLegacyPools(source);
#endif
            var pools=((JObject)source["ports"]).Properties().OrderBy(p=>Int32.Parse(p.Name)).ToArray();
            Require(pools.Length<=100,"池数超过隔离范围。");
#if M7
            var map=MigrationPorts(pools);
#else
            var map=pools.Select((p,i)=>new {old=Int32.Parse(p.Name),next=29600+i}).ToDictionary(p=>p.old,p=>p.next);
#endif
            Func<int,int> historical=p=>{
                Require(map.ContainsKey(p) || !map.ContainsValue(p),"历史端口映射冲突。");
                return map.ContainsKey(p)?map[p]:p;
            };
            var target=new SecretBox(newKey ?? SecretBox.Token());
            var origin=new SecretBox((string)capture["key"]);
            var browser=new SecretBox((string)capture["browserKey"]);
            foreach(var spec in schema.Properties())
            using(var db=new Database(Path.Combine(directory,spec.Name+".sqlite"),spec.Value))
            {
                db.Transaction(()=>{
                    switch(spec.Name)
                    {
                        case "subscriptions":
                            Rekey(db,"subscriptions","url_encrypted",origin,target);
                            Rekey(db,"subscription_snapshots","content_encrypted",origin,target);
                            Rekey(db,"subscription_nodes","raw_encrypted",origin,target);
                            foreach(var pool in pools)
                                foreach(string id in pool.Value["nodeIds"])
                                    Require(db.One("SELECT 1 FROM subscription_nodes WHERE id=?",id)!=null,"找不到代理池引用的节点。");
                            break;
                        case "browser-integrations":
                            Rekey(db,"roxy_config","api_key_encrypted",browser,target);
                            db.Query("UPDATE roxy_bindings SET port=-port");
                            foreach(var row in db.Query("SELECT port FROM roxy_bindings"))
                                db.Query("UPDATE roxy_bindings SET port=? WHERE port=?",map[-(int)row["port"]],(int)row["port"]);
                            break;
                        case "proxy-sessions":
                            db.Query("UPDATE proxy_sessions SET port=-port");
                            foreach(var row in db.Query("SELECT * FROM proxy_sessions"))
                            {
                                var entry=Files.Parse((string)row["record"]);
                                int p=-(int)row["port"];
                                Require(p==(int)entry["port"] && (string)row["state"]==(string)entry["state"],"会话索引不一致。");
                                int next=(string)row["state"]=="ended"?historical(p):map[p];
                                entry["port"]=next;
                                db.Query("UPDATE proxy_sessions SET port=?,record=? WHERE session_id=?",next,Files.Json(entry),(string)row["session_id"]);
                            }
                            db.Query("UPDATE proxy_session_cursor SET port=-port");
                            foreach(var row in db.Query("SELECT * FROM proxy_session_cursor"))
                                db.Query("UPDATE proxy_session_cursor SET port=? WHERE port=?",historical(-(int)row["port"]),(int)row["port"]);
                            break;
                        case "observability":
                            db.Query("DELETE FROM observation_meta WHERE key='settings'");
                            foreach(var row in db.Query("SELECT id,target_id FROM observations WHERE kind='port'"))
                                db.Query("UPDATE observations SET target_id=? WHERE id=?",historical((int)row["target_id"]).ToString(),(long)row["id"]);
                            break;
                        case "api-tokens":
                            foreach(var row in db.Query("SELECT scopes FROM api_tokens"))
                                Require(JArray.Parse((string)row["scopes"]).Values<string>().All(s=>new[]{"read","ports:write","subscriptions:write"}.Contains(s)),"令牌权限无效。");
                            break;
                    }
                });
                Require((string)db.One("PRAGMA integrity_check")["integrity_check"]=="ok" && db.One("PRAGMA foreign_key_check")==null,"数据库校验未通过。");
            }
            Files.Save(Path.Combine(directory,"pools.json"),new {version=2,ports=pools.ToDictionary(p=>map[Int32.Parse(p.Name)],p=>p.Value)});
            if(newKey!=null) return "冷备转换完成。";
            foreach(var name in names)
            {
                string file=Path.Combine(directory,name);
                var backup=Convert.FromBase64String((string)files[name]["data"]);
                File.WriteAllBytes(file,backup);
                Require(File.ReadAllBytes(file).SequenceEqual(backup),"回退内容不一致。");
            }
            return "七个数据库、密钥转换和逐文件回退检查通过。\n"+String.Join("    ",map.Select(k=>k.Key+" → "+k.Value));
        }

        void Rehearse()
        {
            Require(!testing,"验收模式禁止访问真实 Docker 数据。");
            string directory=Local("rehearsal-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try { view.report=TransformCopy(directory,Capture()); }
            finally
            {
                Layout.Plain(directory);
                foreach(var file in Directory.GetFiles(directory)) File.Delete(file);
                Directory.Delete(directory);
            }
        }
    }
}
