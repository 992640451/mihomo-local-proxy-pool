using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ProxyPortManager
{
    internal static class BlueStacks
    {
        // HD-Player can run elevated. Query the image with limited rights, without
        // opening its modules or relying on the name of the process alone.
        [DllImport("kernel32.dll")]
        static extern SafeProcessHandle OpenProcess(int access,bool inherit,int pid);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(SafeProcessHandle process,int flags,StringBuilder path,ref int length);

        static bool Owns(string player,int port)
        {
            bool owned=false;
            foreach(var process in Process.GetProcessesByName("HD-Player"))
            using(process)
            {
                if(owned)continue;
                using(var handle=OpenProcess(0x1000,false,process.Id))
                {
                    int size=1024;
                    var path=new StringBuilder(size);
                    owned=!handle.IsInvalid && QueryFullProcessImageName(handle,0,path,ref size) &&
                        String.Equals(path.ToString(),player,StringComparison.OrdinalIgnoreCase) && EntryTable.Owns(process.Id,port);
                }
            }
            return owned;
        }

        internal static string DeviceId(string androidId)
        {
            // Keep the same keys as generic Android bindings created before 1.7.4.
            return SecretBox.Hex("android:"+androidId).Substring(0,24);
        }

        internal static Device[] Parse(IEnumerable<string> lines,Func<int,bool> owns)
        {
            var rows=new Dictionary<string,Dictionary<string,string>>();
            bool enabled=false;
            var field=new Regex("^bst\\.instance\\.([A-Za-z0-9_-]+)\\.(display_name|android_id|adb_port|status\\.adb_port)=\"([^\"]*)\"$");
            foreach(string line in lines)
            {
                if(line=="bst.enable_adb_access=\"1\"")enabled=true;
                var m=field.Match(line);
                if(!m.Success)continue;
                string key=m.Groups[1].Value;
                if(!rows.ContainsKey(key))rows.Add(key,new Dictionary<string,string>());
                rows[key].Add(m.Groups[2].Value,m.Groups[3].Value);
            }
            var list=new List<Device>();
            foreach(var row in rows)
            {
                string value,name,id;
                int port;
                var data=row.Value;
                if(!data.TryGetValue("android_id",out id) || !Regex.IsMatch(id,"^[a-fA-F0-9]{8,32}$"))continue;
                if(!data.TryGetValue("display_name",out name) || String.IsNullOrWhiteSpace(name))name=row.Key;
                if(!data.TryGetValue("status.adb_port",out value))data.TryGetValue("adb_port",out value);
                bool valid=Int32.TryParse(value,out port) && port>=1024 && port<=65535;
                list.Add(new Device{id=DeviceId(id.ToLowerInvariant()),name=name,blueInstance=row.Key,
                    serial=valid?"127.0.0.1:"+port:null,
                    state=!enabled?"adbDisabled":!valid?"unverified":owns(port)?"waiting":"offline"});
            }
            foreach(var group in list.Where(d=>d.serial!=null).GroupBy(d=>d.serial).Where(g=>g.Count()>1))
                foreach(var d in group)d.state="ambiguous";
            foreach(var group in list.GroupBy(d=>d.id).Where(g=>g.Count()>1))
                foreach(var d in group){d.state="ambiguous";d.id="bluestacks:duplicate:"+d.blueInstance;}
            return list.ToArray();
        }

        internal static Device[] List(out string adb)
        {
            adb=null;
            using(var hive=RegistryKey.OpenBaseKey(RegistryHive.LocalMachine,RegistryView.Registry64))
            using(var key=hive.OpenSubKey(@"SOFTWARE\BlueStacks_nxt"))
            {
                if(key==null)return new Device[0];
                string dir=key.GetValue("InstallDir") as string, data=key.GetValue("UserDefinedDir") as string;
                foreach(string path in new[]{dir,data})
                    if(String.IsNullOrEmpty(path) || !Regex.IsMatch(path,@"^[A-Za-z]:\\"))throw new InvalidDataException();
                string player=Path.GetFullPath(Path.Combine(dir,"HD-Player.exe"));
                if(!File.Exists(player))return new Device[0];
                string bundled=Path.Combine(dir,"HD-Adb.exe");
                if(File.Exists(bundled))adb=bundled;
                return Parse(File.ReadLines(Path.Combine(data,"bluestacks.conf"),Encoding.UTF8),port=>Owns(player,port));
            }
        }
    }
}
