using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace ProxyPortManager
{
    internal sealed class WorkerStatus
    {
        public string @event { get; set; }
        public string message { get; set; }
        public string version { get; set; }
        public string endpoint { get; set; }
        public int latency { get; set; }
        public int corePid { get; set; }
    }

    internal sealed class WorkerSession : IDisposable
    {
        readonly NamedPipeServerStream pipe;
        readonly WorkerJob job;
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        readonly TaskCompletionSource<bool> closed = new TaskCompletionSource<bool>();
        bool stopping;
        bool disposed;
        public int ProcessId { get { return job.ProcessId; } }

        public WorkerSession(string root)
        {
            var name = "PPM-M0-" + Guid.NewGuid().ToString("N");
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User,
                PipeAccessRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 4096, 4096, security);
            try { job = new WorkerJob(root, name); }
            catch { pipe.Dispose(); throw; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out int pid);

        public async Task RunAsync(Action<WorkerStatus> receive)
        {
            try
            {
                await Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
                int pid;
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid) || pid != ProcessId)
                    throw new IOException("Unexpected local worker");
                if (stopping) return;
                await SendAsync("start");
                using (var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true))
                {
                    string line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        if (stopping) continue;
                        var status = json.Deserialize<WorkerStatus>(line);
                        if (status.@event != "ready" && status.@event != "error")
                            throw new InvalidDataException();
                        receive(status);
                        if (disposed) return;
                    }
                }
            }
            catch (IOException) { if (!stopping) throw; }
            catch (ObjectDisposedException) { if (!stopping) throw; }
            finally { closed.TrySetResult(true); }
        }

        public Task ProbeAsync() { return SendAsync("probe"); }

        Task SendAsync(string command)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(command + "\n");
            return pipe.WriteAsync(bytes, 0, bytes.Length);
        }

        public async Task StopAsync()
        {
            if (stopping) return;
            stopping = true;
            try
            {
                if (pipe.IsConnected)
                {
                    await SendAsync("stop");
                    await Task.WhenAny(closed.Task, Task.Delay(4000));
                }
            }
            catch (IOException) { }
            finally { Dispose(); }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            stopping = true;
            job.Dispose();
            pipe.Dispose();
        }
    }
}
