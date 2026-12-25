using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace ProxyPortManager
{
    // Public fields are populated by JavaScriptSerializer.
#pragma warning disable 0649
    internal class Node
    {
#if M7
        public string code,country;
        [Newtonsoft.Json.JsonIgnore,System.Web.Script.Serialization.ScriptIgnore]
        public System.Windows.Media.ImageSource RegionImage {get{return DesktopApp.RegionImage(code);}}
        [Newtonsoft.Json.JsonIgnore,System.Web.Script.Serialization.ScriptIgnore]
        public string DisplayName {get{return DesktopApp.ShortName(name);}}
        [Newtonsoft.Json.JsonIgnore,System.Web.Script.Serialization.ScriptIgnore]
        public string Description {get{return provider+" · "+country+" · "+type;}}
#endif
        public string id, name, type, provider, providerId;
        public override string ToString() { return name + "    ·    " + provider; }
    }
    internal class Subscription
    {
#if M6
        public int intervalSeconds,priority;
#if M7
        public string masked;
#endif
#endif
        public string id, name;
        public bool remote, enabled, failed;
        public int count;
        public long updated, due;
    }
    internal class Pool
    {
#if M6
        public string alias,optionsJson;
#if M7
        public string activeId,probeState,probeCode,probeDetail;
#endif
        public long created;
#endif
        public int port;
        public string name, protocol, strategy, probe, session, sessionId, sessionNode, browser, browserState;
        public string[] ids;
        public bool enabled, stale;
        public string Address { get { return "127.0.0.1:" + port; } }
        public override string ToString() { return port + "    ·    " + name; }
    }
    internal class Device
    {
#if M5
#if M7
        public int nextPort;
#endif
        public bool mumu;
        public bool Genymotion { get { return id!=null && id.StartsWith("genymotion:",StringComparison.Ordinal); } }
        public bool verifiedGenymotion;
        public string blueInstance;
        public bool verifiedBlueStacks;
        public string Platform { get { return Genymotion?"Genymotion":blueInstance!=null?"BlueStacks":mumu?"MuMu":"Android"; } }
        public bool LocalEmulator { get { return mumu || (Genymotion && verifiedGenymotion) || (blueInstance!=null && verifiedBlueStacks); } }
        public bool CanTunnel {
            get {
                int major;
                return LocalEmulator && Int32.TryParse((android??"").Split('.')[0],out major) && major>=10;
            }
        }
        public string mode,check,detail,boot,vpnIssue;
#endif
        public string id, name, serial, android, state, proxy;
        public int port;
    }
    internal partial class Snapshot
    {
        public string @event, action, message, error, version, scanError;
        public int corePid, bindings, pending;
        public bool api;
        public Pool[] pools;
        public Node[] nodes;
        public Subscription[] subscriptions;
        public Device[] devices;
    }

#pragma warning restore 0649
    internal sealed partial class Session : IDisposable
    {
#if !M4
        readonly NamedPipeServerStream pipe;
        readonly WorkerJob job;
        readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
        TaskCompletionSource<Snapshot> waiting;
        bool disposed;
        public int WorkerPid { get { return job.ProcessId; } }
        public event Action<string> Failed;

        public Session(string root)
        {
            string name = "PPM-" + DesktopApp.Stage + "-" + Guid.NewGuid().ToString("N");
            var acl = new PipeSecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User, PipeAccessRights.FullControl, AccessControlType.Allow));
            pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, 65536, 65536, acl);
            try { job = new WorkerJob(root, name); }
            catch { pipe.Dispose(); throw; }
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out int pid);

#endif
        static string ReadKey(string directory)
        {
            Directory.CreateDirectory(directory);
            string file = Path.Combine(directory, "master.dpapi");
            if (!File.Exists(file))
            {
                if (File.Exists(Path.Combine(directory, "subscriptions.sqlite")))
                    throw new IOException("缺少原订阅密钥，请从备份恢复。");
                byte[] key = new byte[32];
                using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(key);
                var encrypted = ProtectedData.Protect(key, null, DataProtectionScope.CurrentUser);
                using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                    stream.Write(encrypted, 0, encrypted.Length);
            }
            return Convert.ToBase64String(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser));
        }

#if !M4
        public async Task<Snapshot> StartAsync(string directory, bool verify, bool checking = false)
        {
            var connection = Task.Factory.FromAsync(pipe.BeginWaitForConnection, pipe.EndWaitForConnection, null);
            if (await Task.WhenAny(connection, Task.Delay(18000)) != connection)
                throw new IOException("工作进程启动超时。");
            await connection;
            int pid;
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid) || pid != WorkerPid)
                throw new IOException("无法验证本地工作进程。");
            var key = ReadKey(directory);
            ReadResponses();
            var result = await CallAsync(new { action = "start", directory, key, verify, checking });
#if M2
            while (result.@event == "login")
            {
                if (verify) throw new IOException("验收目录需要登录。");
                var credentials = ((DesktopApp)System.Windows.Application.Current).Login(result.error);
                if (credentials == null) throw new IOException("登录已取消。");
                result = await CallAsync(credentials);
            }
#endif
            return result;
        }

        async void ReadResponses()
        {
            string reason = "工作进程意外退出，待恢复的设备将在下次启动时处理。";
            try
            {
                using (var reader = new StreamReader(pipe, Encoding.UTF8, false, 65536, true))
                {
                    string line;
                    while ((line = await reader.ReadLineAsync()) != null)
                    {
                        var data = json.Deserialize<Snapshot>(line);
                        if (data.@event == "fatal") { reason = data.error; break; }
                        var response = waiting;
                        waiting = null;
                        if (response == null) throw new InvalidDataException();
                        response.TrySetResult(data);
                        if (data.@event == "stopped" || disposed) return;
                    }
                }
            }
            catch (Exception) { if (disposed) return; }
            if (disposed) return;
            var request = waiting;
            waiting = null;
            if (request != null) request.TrySetException(new IOException(reason));
            else if (Failed != null) Failed(reason);
        }

        // The UI dispatches one operation at a time, including refresh and shutdown.
        public async Task<Snapshot> CallAsync(object command)
        {
            if (waiting != null || disposed) throw new IOException("当前会话不可用。");
            var response = waiting = new TaskCompletionSource<Snapshot>();
            byte[] bytes = Encoding.UTF8.GetBytes(json.Serialize(command) + "\n");
            await pipe.WriteAsync(bytes, 0, bytes.Length);
            if (await Task.WhenAny(response.Task, Task.Delay(180000)) != response.Task)
                throw new IOException("操作超时，已停止桌面内核。");
            return await response.Task;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            job.Dispose();
            pipe.Dispose();
            if (waiting != null) waiting.TrySetCanceled();
        }
#endif
    }
}
