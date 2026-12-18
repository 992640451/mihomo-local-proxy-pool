using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace ProxyPortManager
{
    internal static class CompanionFiles
    {
        internal static string Verify(string root,string name)
        {
            string path=Path.Combine(root,"runtime",name);
            string digest=(string)Files.Parse(Files.Resource("tun-hashes.json"))[name];
            using(var hash=SHA256.Create())
            using(var file=File.OpenRead(path))
                if(BitConverter.ToString(hash.ComputeHash(file)).Replace("-","")!=digest)
                    throw new UserError("整机代理组件校验失败，请重新安装桌面版。");
            return path;
        }
    }

    internal interface IGateway : IDisposable
    {
        bool Alive {get;}
        int Forward {get;}
    }

    // Only the job member may receive the VPN key. Closing the pipe and
    // closing the job each independently terminate the per-device gateway.
    internal sealed class Gateway : IGateway
    {
        [DllImport("kernel32.dll",SetLastError=true)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int pid);
        readonly NamedPipeServerStream pipe;
        WorkerJob job;
        Process process;
        public int Forward {get;private set;}
        public bool Alive {get {return process!=null && !process.HasExited && pipe.IsConnected;}}

        internal Gateway(string root,int forward,int port,string key)
        {
            if(port<29600 || port>29699 || forward<1 || forward>65535) throw new ArgumentOutOfRangeException();
            Forward=forward;
            var name="ppm-vpn-"+Guid.NewGuid().ToString("N");
            var acl=new PipeSecurity();
            acl.SetAccessRuleProtection(true,false);
            acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,PipeAccessRights.FullControl,AccessControlType.Allow));
            pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,acl);
            try
            {
                var connection=Task.Factory.FromAsync(pipe.BeginWaitForConnection,pipe.EndWaitForConnection,null);
                job=new WorkerJob(CompanionFiles.Verify(root,"ppm-tun.exe"),name);
                process=Process.GetProcessById(job.ProcessId);
                int pid;
                if(!connection.Wait(5000) || !GetNamedPipeClientProcessId(pipe.SafePipeHandle,out pid) || pid!=job.ProcessId)
                    throw new IOException();
                var data=Encoding.ASCII.GetBytes(forward+" "+port+" "+key+"\n");
                pipe.Write(data,0,data.Length);
                var reply=new StreamReader(pipe,Encoding.ASCII,false,128,true).ReadLineAsync();
                if(!reply.Wait(8500) || reply.Result!="ready" || !Alive) throw new IOException();
            }
            catch
            {
                Dispose();
                throw new UserError("整机通道握手失败，请检查 ADB 和 MuMu 中的 VPN。");
            }
        }

        public void Dispose()
        {
            if(job!=null) job.Dispose();
            pipe.Dispose();
            if(process!=null){process.WaitForExit(2000);process.Dispose();process=null;}
        }
    }
}
