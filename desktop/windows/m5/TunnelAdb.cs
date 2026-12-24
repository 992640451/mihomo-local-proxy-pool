using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace ProxyPortManager
{
    internal interface ITunnelAdb
    {
        string ListForwards();
        int Forward(string serial,string target);
        void Remove(string serial,int port);
        void Install(string serial,string file,bool replace);
        string Probe(string serial);
    }

    internal sealed partial class Adb : ITunnelAdb
    {
        // A loopback serial alone does not prove this is a MuMu instance.
        static bool LocalMuMu(string serial)
        {
            var m=Regex.Match(serial,@"^127\.0\.0\.1:(\d{4,5})$");
            if(!m.Success) return false;
            foreach(string name in new[]{"MuMuNxDevice","MuMuPlayer"})
                foreach(var process in Process.GetProcessesByName(name))
                    using(process) if(EntryTable.Owns(process.Id,Int32.Parse(m.Groups[1].Value))) return true;
            return false;
        }

        public string ListForwards() {return Run(null,"host:list-forward");}
        public int Forward(string serial,string target)
        {
            if(readOnly) throw new InvalidOperationException();
            var listener=new TcpListener(IPAddress.Loopback,0);
            listener.Start();
            int port=((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            Run(null,"host-serial:"+serial+":forward:norebind:tcp:"+port+";"+target);
            return port;
        }
        public void Remove(string serial,int port)
        {
            if(readOnly) throw new InvalidOperationException();
            Run(null,"host-serial:"+serial+":killforward:tcp:"+port);
        }
        public void Install(string serial,string file,bool replace)
        {
            if(readOnly) throw new InvalidOperationException();
            var bytes=File.ReadAllBytes(file);
            // -S with no path streams stdin. Android 15 can reject a trailing
            // standalone '-' as an unknown option before reading the APK.
            string command="exec:cmd package install "+(replace?"-r ":"")+"-S "+bytes.Length;
            if(!Regex.IsMatch(Run(serial,command,45000,bytes),@"(?m)^Success\b"))
                throw new UserError("配套应用安装失败，请检查授权、空间或签名。已有应用不会被卸载。");
        }
        public string Probe(string serial)
        {
            if(readOnly) throw new InvalidOperationException();
            return Run(serial,"shell:am instrument -w -r -e network full org.localprobe.pathcheck/.PathCheck",35000);
        }
    }
}
