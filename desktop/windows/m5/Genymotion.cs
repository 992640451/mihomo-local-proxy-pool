using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    // Desktop QEMU instances only. A loopback ADB address, Android model or
    // process name alone is not sufficient to authorize installing a VPN.
    internal static class Genymotion
    {
        const string Installer=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{6D180286-D4DF-40EF-9227-923B9C07C08A}_is1";
        internal static string DirectoryPath()
        {
            foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
            try
            {
                using(var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,view))
                using(var key=hive.OpenSubKey(Installer))
                {
                    if(key==null || (string)key.GetValue("Publisher")!="Genymobile")continue;
                    string dir=key.GetValue("InstallLocation") as string;
                    if(!String.IsNullOrEmpty(dir) && Path.IsPathRooted(dir) && !dir.StartsWith(@"\\") &&
                        File.Exists(Path.Combine(dir,"gmtool.exe")))return Path.GetFullPath(dir);
                }
            }
            catch(System.Security.SecurityException){}
            catch(UnauthorizedAccessException){}
            catch(IOException){}
            return null;
        }

        static bool Owns(string dir,int port)
        {
            string qemu=Path.Combine(dir,@"qemu\x86_64\qemu-system-x86_64.exe");
            bool owned=false;
            foreach(var p in Process.GetProcessesByName("qemu-system-x86_64"))
            using(p)
            try
            {
                if(!owned && String.Equals(p.MainModule.FileName,qemu,StringComparison.OrdinalIgnoreCase))
                    owned=EntryTable.Owns(p.Id,port);
            }
            catch(System.ComponentModel.Win32Exception){}
            catch(InvalidOperationException){}
            return owned;
        }

        internal static Device[] Parse(string json,Func<int,bool> owns)
        {
            var result=Files.Parse(json);
            var rows=result["instances"] as JArray;
            if((int?)result["exit_code"]!=0 || rows==null)throw new InvalidDataException();
            var list=new List<Device>();
            foreach(var row in rows.OfType<JObject>())
            {
                Guid uuid;
                if(!Guid.TryParseExact((string)row["uuid"],"D",out uuid) || uuid==Guid.Empty)continue;
                string name=(string)row["name"], serial=(string)row["adb_serial"];
                int port=(int?)row["adb_serial_port"]??0;
                bool local=port>0 && port<=65535 && serial=="127.0.0.1:"+port;
                bool on=(string)row["state"]=="on";
                var image=row.SelectToken("recipe.osimage.android_version");
                list.Add(new Device{
                    id="genymotion:"+uuid.ToString("N"),name=String.IsNullOrWhiteSpace(name)?"Genymotion":name,
                    android=(string)image,serial=local?serial:null,
                    state=!on?"offline":local && owns(port)?"waiting":"unverified"
                });
            }
            // Never choose one of two instances claiming the same endpoint.
            if(list.GroupBy(d=>d.id).Any(g=>g.Count()!=1))throw new InvalidDataException();
            foreach(var group in list.Where(d=>d.serial!=null && d.state!="offline").GroupBy(d=>d.serial))
                if(group.Count()>1)foreach(var d in group)d.state="ambiguous";
            return list.ToArray();
        }

        internal static Device[] List(string dir)
        {
            if(dir==null)return new Device[0];
            using(var child=Process.Start(new ProcessStartInfo(Path.Combine(dir,"gmtool.exe"),"--format compactjson admin list"){
                WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,StandardOutputEncoding=Encoding.UTF8}))
            {
                var output=child.StandardOutput.ReadToEndAsync();
                if(!child.WaitForExit(4000)){child.Kill();throw new TimeoutException();}
                if(child.ExitCode!=0)throw new InvalidDataException();
                return Parse(output.GetAwaiter().GetResult(),port=>Owns(dir,port));
            }
        }
    }
}
