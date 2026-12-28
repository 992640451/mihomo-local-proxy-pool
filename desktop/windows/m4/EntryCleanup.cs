using System;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        // Never recurse into a profile or follow junctions. The only disposable
        // files are the isolated worker's config, its atomic temp and its cache.
        static bool EntryDirectory(string path,bool previousRun)
        {
            Guid id;
            string name=Path.GetFileName(path);
            if(!name.StartsWith("entry-",StringComparison.Ordinal) ||
                !Guid.TryParseExact(name.Substring(6),"N",out id))return false;
            Layout.Plain(path);
            var files=new DirectoryInfo(path).GetFileSystemInfos();
            foreach(var file in files)
            {
                if((file.Attributes & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=0 ||
                    (file.Name!="config.yaml" && file.Name!="config.yaml.tmp" && file.Name!="cache.db"))return false;
            }
            if(!previousRun)return true;
            var config=files.FirstOrDefault(f=>f.Name=="config.yaml");
            if(config==null)return files.All(f=>f.Name=="cache.db");
            var data=Files.Read(config.FullName);
            var proxies=data["proxies"] as JArray;
            var rules=data["rules"] as JArray;
            return (string)data["bind-address"]=="127.0.0.1" && (bool?)data["allow-lan"]==false &&
                proxies!=null && proxies.Count==1 && (string)proxies[0]["name"]=="ppm-check" &&
                rules!=null && rules.Count==1 && (string)rules[0]=="MATCH,ppm-check";
        }

        // The result reports whether credential-bearing files were removed.
        // Cache files can remain locked briefly after process termination.
        static bool ReleaseEntryDirectory(string path,bool previousRun=false)
        {
            bool configRemoved=false;
            int retries=previousRun?0:5;
            for(int attempt=0;attempt<=retries;attempt++)
            {
                if(attempt!=0)Thread.Sleep(40<<(attempt-1));
                try
                {
                    if(!EntryDirectory(path,previousRun))return false;
                    File.Delete(Path.Combine(path,"config.yaml"));
                    File.Delete(Path.Combine(path,"config.yaml.tmp"));
                    configRemoved=true;
                    File.Delete(Path.Combine(path,"cache.db"));
                    Directory.Delete(path);
                    return true;
                }
                catch(DirectoryNotFoundException){return true;}
                catch(IOException){}
                catch(UnauthorizedAccessException){}
            }
            return configRemoved;
        }

        // Called under the profile lock before any new candidate worker starts.
        void CleanPreviousEntryDirectories()
        {
            foreach(string path in Directory.GetDirectories(profile,"entry-*"))
            {
                try {ReleaseEntryDirectory(path,true);}
                catch(Exception) { /* Keep unrecognized or damaged files intact. */ }
            }
        }
    }
}
