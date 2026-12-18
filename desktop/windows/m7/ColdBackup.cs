using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        const string Manager="proxy-port-manager",Engine="proxy-port-manager-mihomo";
        internal static string BackupRoot {get{return MigrationHome;}}
        const string LocalDocker="--host npipe:////./pipe/docker_engine ";
        static readonly string MigrationHome=Path.Combine(Layout.Data,"migration");
        static readonly string DockerExe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"Docker\Docker\resources\bin\docker.exe");

        // All Docker subcommands here are reads against the local Windows named pipe.
        // Never include CLI stderr or inspect output in a user-facing exception.
        static void DockerRead(string args,Action<Stream> read,int timeout=15000)
        {
            var start=new ProcessStartInfo(DockerExe,LocalDocker+args){
                UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            start.EnvironmentVariables.Remove("DOCKER_CONTEXT");
            start.EnvironmentVariables.Remove("DOCKER_HOST");
            using(var child=Process.Start(start))
            using(var watchdog=new Timer(_=>{try{if(!child.HasExited)child.Kill();}catch{}},null,timeout,-1))
            {
                try
                {
                    child.BeginErrorReadLine();
                    read(child.StandardOutput.BaseStream);
                    child.WaitForExit();
                    Require(child.ExitCode==0,"无法读取本机 Docker，请核对容器名称、状态和 Docker Desktop。");
                }
                finally {try{if(!child.HasExited)child.Kill();}catch{}}
            }
        }
        static string DockerText(string args)
        {
            string result=null;
            DockerRead(args,stream=>{
                using(var reader=new StreamReader(stream,Encoding.UTF8))
                {
                    var text=new char[4194304];
                    int length=reader.ReadBlock(text,0,text.Length);
                    Require(length<text.Length,"Docker 元数据过大。");
                    result=new string(text,0,length);
                }
            });
            return result;
        }
        static string Volume(JToken container,string path)
        {
            var mount=container["Mounts"].SingleOrDefault(m=>(string)m["Destination"]==path);
            Require(mount!=null && (string)mount["Type"]=="volume" && Regex.IsMatch((string)mount["Name"]??"","^[a-zA-Z0-9][a-zA-Z0-9_.-]+$"),
                "没有找到预期的 Docker 数据卷。");
            return (string)mount["Name"];
        }
        static JArray InspectDeployment(bool offline)
        {
            var items=JArray.Parse(DockerText("inspect --type container "+Manager+" "+Engine));
            Require(items.Count==2 && (string)items[0]["Name"]=="/"+Manager && (string)items[1]["Name"]=="/"+Engine,
                "请核对原管理容器和内核容器。");
            var data=Volume(items[0],"/data");
            var coreVolume=Volume(items[1],"/home/mihomo");
            Require(data!=coreVolume && Volume(items[0],"/mihomo")==coreVolume,"两个容器的卷映射不一致。");
            if(!offline)return items;
            foreach(var item in items)
            {
                var state=item["State"];
                string policy=(string)item["HostConfig"]["RestartPolicy"]["Name"];
                Require((string)state["Status"]=="exited" && (bool?)state["Running"]==false &&
                    (policy=="no" || policy=="unless-stopped"),"两个旧容器须已正常停止，且不能配置为始终自动重启。程序不会代为停止。");
            }
            foreach(string volume in new[]{data,coreVolume})
                Require(String.IsNullOrWhiteSpace(DockerText("ps --quiet --filter volume="+volume)),"仍有运行中的容器挂载原卷。");
            var listeners=IPGlobalProperties.GetIPGlobalProperties();
            var occupied=listeners.GetActiveTcpListeners().Concat(listeners.GetActiveUdpListeners()).Select(ep=>ep.Port)
                .Where(p=>p==4173 || p==19090 || (p>=17891 && p<=17893) || (p>=17900 && p<=17999)).Distinct().ToArray();
            Require(occupied.Length==0,"旧部署端口仍被占用，请先核对 "+String.Join("、",occupied));
            return items;
        }
        static string SourceStamp(JArray items)
        {
            return SecretBox.Hex(Files.Json(items.Select(c=>new {id=c["Id"],image=c["Image"],ended=c["State"]["FinishedAt"],
                startedAt=c["State"]["StartedAt"],mounts=c["Mounts"].OrderBy(m=>(string)m["Destination"],StringComparer.Ordinal),
                config=c["Config"],policy=c["HostConfig"]["RestartPolicy"]})));
        }
        static Dictionary<string,string> EffectiveSettings(JToken manager)
        {
            var env=new Dictionary<string,string>();
            foreach(var item in manager["Config"]["Env"].Values<string>())
            {
                int i=item.IndexOf('=');
                if(i>0 && item.Length>i+1)env[item.Substring(0,i)]=item.Substring(i+1);
            }
            Require(env.ContainsKey("SUBSCRIPTION_DB") && env["SUBSCRIPTION_DB"]=="/data/subscriptions.sqlite" &&
                env.ContainsKey("EMBEDDED_CORE_STATE_PATH") && env["EMBEDDED_CORE_STATE_PATH"]=="/data/embedded-core.json",
                "仅支持标准管理器数据路径。");
            string key;
            Require(env.TryGetValue("SUBSCRIPTION_MASTER_KEY",out key) || env.TryGetValue("EMBEDDED_CORE_SECRET",out key) ||
                env.TryGetValue("AUTH_PASSWORD_SCRYPT",out key),"原订阅密钥缺失。");
            env["SUBSCRIPTION_MASTER_KEY"]=key;
            return env;
        }
        static string MigrationFolder(string id)
        {
            Layout.Plain(Layout.Data);
            Layout.Ensure(MigrationHome);
            string path=Path.Combine(MigrationHome,Layout.Identifier(id));
            if(Directory.Exists(path))Layout.Plain(path);
            return path;
        }
        static SecretBox VaultKey(string folder)
        {
            Layout.Plain(Path.Combine(folder,"master.dpapi"));
            return new SecretBox(ReadKey(folder));
        }
        static JObject ReadSealed(string folder,string name,SecretBox vault)
        {
            string path=Path.Combine(folder,name);
            Layout.Plain(path);
            return Files.Parse(vault.Open((string)Files.Read(path)["protected"]));
        }
        static void WriteSealed(string folder,string name,SecretBox vault,object data)
        {
            Files.Save(Path.Combine(folder,name),new {@protected=vault.Seal(Files.Json(data))});
        }
        static JObject ReadManifest(string folder,SecretBox vault)
        {
            var info=ReadSealed(folder,"backup.json",vault);
            Require((int)info["version"]==1 && (string)info["id"]==Path.GetFileName(folder),"冷备清单与目录不匹配。");
            foreach(string part in new[]{"data","core"})
            {
                var path=Path.Combine(folder,part+".sealed");
                Layout.Plain(path);
                Require(Package.Digest(path)==(string)info[part]["sha"],"冷备文件摘要不一致。");
            }
            return info;
        }

        // Keep Docker's original tar streams including Unix metadata. Each encrypted
        // record is authenticated, and the sealed manifest covers the whole sequence.
        static object SaveVolume(string source,string path,SecretBox vault)
        {
            long size=0;
            using(var writer=new BinaryWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                DockerRead("cp "+source+" -",stream=>{
                    var bytes=new byte[262144];
                    while(true)
                    {
                        int used=0,n;
                        while(used<bytes.Length && (n=stream.Read(bytes,used,bytes.Length-used))>0)used+=n;
                        if(used==0)break;
                        size+=used;
                        Require(size<=8L*1024*1024*1024,"单卷超过 8 GiB，请使用独立的全卷备份工具。");
                        writer.Write(vault.Seal(Convert.ToBase64String(bytes,0,used)));
                    }
                },600000);
            Require(size>=1024 && size%512==0,"卷存档不完整。");
            return new {bytes=size,sha=Package.Digest(path)};
        }
        static IEnumerable<byte[]> ReadVolume(string folder,string part,SecretBox vault,JObject info)
        {
            long total=0;
            using(var reader=new BinaryReader(File.OpenRead(Path.Combine(folder,part+".sealed"))))
            {
                Require(Package.Digest(reader.BaseStream)==(string)info[part]["sha"],"卷摘要已变化。");
                reader.BaseStream.Position=0;
                while(reader.BaseStream.Position<reader.BaseStream.Length)
                {
                    var buffer=Convert.FromBase64String(vault.Open(reader.ReadString()));
                    total+=buffer.Length;
                    Require(buffer.Length>0 && buffer.Length%512==0,"卷数据损坏。");
                    yield return buffer;
                }
            }
            Require(total==(long)info[part]["bytes"],"卷长度不匹配。");
        }
        static string BackupDeployment()
        {
            var source=InspectDeployment(true);
            EffectiveSettings(source[0]);
            string id=Guid.NewGuid().ToString("N"),folder=MigrationFolder(id);
            Layout.Ensure(folder);
            var vault=new SecretBox(ReadKey(folder));
            string stamp=SourceStamp(source);
            var data=SaveVolume(Manager+":/data",Path.Combine(folder,"data.sealed"),vault);
            var core=SaveVolume(Engine+":/home/mihomo",Path.Combine(folder,"core.sealed"),vault);
            Require(SourceStamp(InspectDeployment(true))==stamp,"备份期间部署已变化，未生成有效清单。");
            WriteSealed(folder,"backup.json",vault,new {version=1,id,created=Files.Now,stamp,data,core,source});
            ReadManifest(folder,vault);
            return id;
        }

        static void ExportVolumes(string folder,string file,JObject info,SecretBox vault)
        {
            using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var archive=new ZipArchive(output,ZipArchiveMode.Create))
            {
                foreach(string part in new[]{"data","core"})
                using(var tar=archive.CreateEntry(part+".tar",CompressionLevel.NoCompression).Open())
                    foreach(var chunk in ReadVolume(folder,part,vault,info))tar.Write(chunk,0,chunk.Length);
                using(var writer=new StreamWriter(archive.CreateEntry("deployment.json").Open()))
                    writer.Write(Files.Json(new {info=info["source"],created=info["created"]}));
            }
        }
    }
}
