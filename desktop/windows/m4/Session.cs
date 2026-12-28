using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

// This executable is built directly with csc. Without a target framework
// attribute the CLR uses legacy TLS defaults for subscription downloads.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

namespace ProxyPortManager
{
    internal sealed partial class Session
    {
        readonly string root;
        readonly object gate = new object();
        readonly Dictionary<string,Database> databases = new Dictionary<string,Database>();
        readonly Snapshot view = new Snapshot {
            error="", devices=new Device[0], workspaces=new Team[0], windows=new BrowserWindow[0],
            entries=new Source[0], checks=new Check[0], apiPort=50000, scanError="", interval=600
        };
        string profile, credential;
        JObject settings, account;
        SecretBox box;
        Android devices;
        Timer timer;
        bool testing, closed;
        long nextRefresh, nextProbe;
        readonly Queue<string> queuedChecks = new Queue<string>();
        public int WorkerPid { get { return 0; } }
        public event Action<string> Failed;
        internal Session(string root) { this.root=root; }
        string Version
        {
            get
            {
                var file=Path.Combine(root,"desktop-version.txt");
                return testing && !File.Exists(file) ? "0.0.0" : File.ReadAllText(file).Trim();
            }
        }

        static void Require(bool condition,string message)
        {
            if (!condition) throw new UserError(message);
        }
        string Local(string name) { return Path.Combine(profile,name); }
        static string Error(Exception e)
        {
            return e is UserError ? e.Message : "操作未完成，请检查输入、连接和本机存储。";
        }
        void LoadProfile()
        {
            box = new SecretBox(ReadKey(profile));
            if (File.Exists(Local("account.json")))
                account = Files.Parse(box.Open((string)Files.Read(Local("account.json"))["protected"]));
            view.login = account != null;
            var auth = account ?? new JObject();
            credential = SecretBox.Hex((string)auth["username"]+"\0"+(string)auth["passwordHash"]+"\0"+((string)auth["version"] ?? "1"));
            foreach (var table in Files.Parse(Files.Resource("schema.json")).Properties())
                databases.Add(table.Name,new Database(Local(table.Name+".sqlite"),table.Value));
        }

        bool Authorized()
        {
            if (account == null) return true;
            if (account["token"] == null) return false;
            var hash = SecretBox.Hex((string)account["token"]);
            var sessions = databases["sessions"];
            if (sessions.One("SELECT 1 FROM sessions WHERE token_hash=? AND credential_version=? AND absolute_expires_at>? AND last_seen_at+idle_timeout_ms>?",
                hash,credential,Files.Now,Files.Now)==null) return false;
            sessions.Query("UPDATE sessions SET last_seen_at=? WHERE token_hash=?",Files.Now,hash);
            return true;
        }

        void Remember(bool remember)
        {
            var sessions = databases["sessions"];
            if (account["token"]!=null) sessions.Query("DELETE FROM sessions WHERE token_hash=?",SecretBox.Hex((string)account["token"]));
            account.Remove("token");
            if (remember)
            {
                string token=SecretBox.Token();
                account["token"]=token;
                sessions.Query("INSERT INTO sessions VALUES(?,?,?,?,?,?,?)",SecretBox.Hex(token),(string)account["username"],credential,
                    Files.Now,Files.Now,Files.Now+2592000000L,2592000000L);
            }
            Files.Save(Local("account.json"),new { @protected=box.Seal(Files.Json(account)) });
        }

        public async Task<Snapshot> StartAsync(string directory,bool verify,bool checking=false)
        {
            profile=directory;
            testing=verify;
#if M5
            isolatedCheck=verify && !checking;
#endif
            try
            {
                await Task.Run((Action)LoadProfile);
                if (!checking && !Authorized())
                {
                    Require(!verify,"验收目录需要登录。");
                    for (int attempt=0; ; attempt++)
                    {
                        Require(attempt<8,"登录尝试次数过多。");
                        var input=((DesktopApp)System.Windows.Application.Current).Login(attempt==0 ? "" : "登录信息不正确。");
                        Require(input!=null,"登录已取消。");
                        var data=JObject.FromObject(input);
                        if (!await Task.Run(()=>SecretBox.Matches(account,data))) continue;
                        Remember((bool)data["remember"]);
                        break;
                    }
                }
                return await Task.Run(()=>Start(checking));
            }
            catch (UserError) { throw; }
            catch (Exception e)
            {
                if (verify) Console.Error.WriteLine(e.GetType().Name+" "+e.StackTrace);
                throw new UserError("启动失败，请检查数据、密钥和内核文件。");
            }
        }

        Snapshot Start(bool checking)
        {
#if M5
            if(checking)
                foreach(var file in new[]{"ppm-tun.exe","ppm-lab.apk","ppm-path-check.apk"})
                    CompanionFiles.Verify(root,file);
#endif
            settings=Files.Read(Local("desktop.json"));
#if M6
            LoadMonitoring();
#endif
            view.theme=(string)settings["theme"] ?? "system";
#if M7
            view.refreshSeconds=(int?)settings["refreshSeconds"] ?? 30;
            view.poolOrder=Math.Max(0,Math.Min(4,(int?)settings["poolOrder"]??0));
#endif
            var meta=databases["observability"].One("SELECT value FROM observation_meta WHERE key='settings'");
            if (meta!=null)
            {
                var prefs=Files.Parse((string)meta["value"]);
                view.scheduled=(bool?)prefs["enabled"] ?? false;
                view.interval=(int?)prefs["intervalSeconds"] ?? 600;
            }
            LoadPools();
            LoadBrowser();
            LoadNodes();
            StartCore();
            if (checking)
            {
                Diagnose();
                Require(view.checks.Where(c=>c.name!="订阅刷新").All(c=>c.status=="ok"),"数据或端口检查失败。");
                return Stop();
            }
            CleanPreviousEntryDirectories();
            LoadEntries();
            devices = new Android(Local("devices.json"),testing,null,box,root);
#if M7
            devices.ConsentChanged=ConsentChanged;
#endif
#if M5
            devices.PoolReady=port=>CoreAlive() && EntryTable.Owns(process.Id,port) &&
                Pools().Any(p=>p.port==port && p.enabled && p.protocol=="Mixed" && p.strategy!=Rotation);
#endif
            if (devices.Count>0) view.devices=devices.Scan(true);
            if ((bool?)settings["api"]==true)
                try { SetApi(true); } catch { view.apiError="自动化端口不可用。"; }
            nextProbe=Files.Now+view.interval*1000L;
            timer=new Timer(Tick,null,1000,1000);
            return Snapshot();
        }

        void Tick(object ignored)
        {
            if (!Monitor.TryEnter(gate)) return;
            try
            {
                if (closed) return;
                if (!CoreAlive())
                {
                    Stop();
                    var notify = Failed;
                    if (notify!=null) System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(()=>notify("Mihomo 意外退出，已停止接入。")));
                    return;
                }
                try { CheckWindows(); } catch { view.error="无法确认浏览器状态，已保留会话。"; }
                if (testing) return;
                if (Files.Now>=nextRefresh)
                {
                    nextRefresh=Files.Now+30000;
                    var due=view.subscriptions.FirstOrDefault(s=>s.enabled && s.remote && s.due<=Files.Now);
#if M6
                    if(due!=null)
                    {
                        try {Subscription(JObject.FromObject(new {action="refreshSubscription",due.id}));LogOperation("autoRefresh",true);}
                        catch {LogOperation("autoRefresh",false);throw;}
                    }
#else
                    if (due!=null) Subscription(JObject.FromObject(new {action="refreshSubscription",due.id}));
#endif
                }
#if M6
                ExpireImports();
                ScheduleMonitoring();
#else
                if (!view.scheduled) return;
                if (Files.Now>=nextProbe && queuedChecks.Count==0)
                {
                    nextProbe=Files.Now+view.interval*1000L;
                    foreach (var n in view.nodes) queuedChecks.Enqueue(n.id);
                }
                if (queuedChecks.Count>0) Observe(queuedChecks.Dequeue());
#endif
            }
            catch (Exception e) { view.error=Error(e); }
            finally { Monitor.Exit(gate); }
        }

        public Task<Snapshot> CallAsync(object command)
        {
            return Task.Run(()=>{
                lock(gate)
                {
                    var input=JObject.FromObject(command);
                    if ((string)input["action"]=="stop") return Stop();
                    Require(!closed,"会话已结束。");
                    view.action=(string)input["action"];
                    view.message=view.error="";
                    try { Execute(input); }
                    catch (Exception e)
                    {
                        if (testing && !(e is UserError)) Console.Error.WriteLine(e.GetType().Name+" "+e.StackTrace);
                        view.error=Error(e);
                    }
#if M6
                    LogOperation(view.action,String.IsNullOrEmpty(view.error));
#endif
                    return Snapshot();
                }
            });
        }
        Snapshot Snapshot()
        {
            view.@event="state";
            view.bindings=devices.Count;
            view.scanError=devices.Error;
            view.pools=Pools();
#if M7
            foreach(var device in view.devices){
                Pool next;
                device.nextPort=reconnects.TryGetValue(device.id,out next)?next.port:0;
                string report;
                if(device.state!="connected")deviceReports.Remove(device.id);
                else if(deviceReports.TryGetValue(device.id,out report))device.check=report;
            }
            ReadActiveRoutes(view.pools);
            view.tokens=Tokens(true);
#else
            view.tokens=Tokens();
#endif
            view.api=api!=null;
            var copy=JObject.FromObject(view).ToObject<Snapshot>();
            view.once=null;
            return copy;
        }

        void Execute(JObject input)
        {
            string action=(string)input["action"], id=(string)input["id"];
            int port=(int?)input["port"] ?? 0;
            switch (action)
            {
                case "snapshot": return;
#if M7
                case "appearance":
                    string appearance=(string)input["theme"];
                    Require(new[]{"system","dark","light"}.Contains(appearance),"主题无效。");
                    settings["theme"]=view.theme=appearance;
                    Files.Save(Local("desktop.json"),settings);
                    return;
                case "sortPools":
                    int order=(int)input["order"];
                    Require(order>=0 && order<=4,"排序无效。");
                    settings["poolOrder"]=view.poolOrder=order;
                    Files.Save(Local("desktop.json"),settings);
                    return;
#endif
                case "settings":
                    string theme=(string)input["theme"];
                    var interval=(int)input["interval"];
                    Require(new[]{"system","dark","light"}.Contains(theme) && interval>=300 && interval<=86400,"请检查主题和检测间隔。");
                    view.scheduled=(bool)input["scheduled"];
#if M6
                    if(!view.scheduled && monitor!=null && monitor.scheduled)CancelMonitoring();
#endif
                    view.interval=interval;
                    queuedChecks.Clear();
                    nextProbe=Files.Now+interval*1000L;
                    databases["observability"].Query("INSERT OR REPLACE INTO observation_meta VALUES('settings',?)",
                        Files.Json(new {enabled=view.scheduled,intervalSeconds=interval}));
#if M7
                    if(input["refreshSeconds"]!=null)settings["refreshSeconds"]=view.refreshSeconds=(int)input["refreshSeconds"];
#endif
                    settings["theme"]=view.theme=theme;
                    Files.Save(Local("desktop.json"),settings);
                    return;
                case "forget": Remember(false); return;
                case "diagnose": Diagnose(); return;
                case "rehearse": Rehearse(); return;
                case "scan": case "resume":
                    if(action=="resume") CheckListeners();
#if M7
                    ScanAndReconnect();return;
                case "queueLight": QueueLight(id,port);return;
                case "cancelLight": reconnects.Remove(id);view.message="已取消接入，仍会清理原代理。";return;
                case "vpnSettings":
                    devices.OpenVpnSettings(id);
                    view.message="请在模拟器内核对并断开未使用的 PPM Network Lab 连接。";
                    return;
#else
                    view.devices=devices.Scan(false); return;
#endif
                case "connect":
                    var p=Pools().FirstOrDefault(x=>x.port==port);
                    Require(p!=null && p.enabled && !p.stale && p.protocol!="SOCKS5" && p.strategy!=Rotation,"请选择有效的 HTTP 或 Mixed 代理池。");
#if M5
                    if((string)input["mode"]=="tun")
                    {
                        Require(p.protocol=="Mixed","整机模式需要 Mixed 代理池。");
                        try { view.message=devices.ConnectVpn(id,port); } finally { view.devices=devices.Scan(false); }
#if M7
                        if((bool?)input["verifyExit"]==true)VerifyDevice(id,port,true,true);
#endif
                        return;
                    }
#endif
                    try { devices.Connect(id,port); } finally { view.devices=devices.Scan(false); }
#if M7
                    if((bool?)input["verifyExit"]==true)VerifyDevice(id,port,false,true);
#endif
                    return;
#if M5
#if M7
                case "verifyLight":
                    view.devices=devices.Scan(false);
                    VerifyDevice(id,port,false,false);
                    return;
#endif
                case "verifyVpn":
#if M7
                    VerifyDevice(id,port,true,false);
#else
                    try { view.message=devices.VerifyVpn(id); } finally {view.devices=devices.Scan(false);}
#endif
                    return;
#endif
                case "disconnect":
#if M7
                    reconnects.Remove(id);
                    deviceReports.Remove(id);
#endif
                    devices.Disconnect(id);
                    view.devices=devices.Scan(false);
                    view.message=view.devices.Any(d=>d.id==id && d.port!=0)?"已停止自动接入，设备上线后继续清理。":"已断开。已检查原设置和 ADB 通道。";
                    return;
                case "import": case "refreshSubscription": case "renameSubscription":
                case "enableSubscription": case "removeSubscription":
                    Subscription(input); view.message="订阅已更新"; return;
                case "savePool": case "removePool": SavePool(input,port); return;
                case "begin": Begin(port,Guid.NewGuid().ToString(),"desktop"); return;
                case "end": End(port,id); return;
                case "probe": Probe(port,retryTransport:true); return;
                case "roxyConnect": case "teams": case "windows": case "bind": case "unbind": case "openBrowser":
                    Browser(input,port,id); return;
                case "saveEntry": case "entry": case "sample": Inspect(input,id); return;
                case "api":
                    SetApi((bool)input["enabled"]);
                    settings["api"]=api!=null;
                    Files.Save(Local("desktop.json"),settings); return;
                case "token": case "revoke": ManageToken(input); return;
#if M6
                case "patchSubscription": Subscription(input); return;
                case "repairPool": RepairPool(port,input); return;
                case "refreshAll": RefreshAll(); return;
                case "applyPreview": ApplyPreview(input); return;
#endif
                default: throw new UserError("无法识别的操作。");
            }
        }

        void Diagnose()
        {
            var checks=new List<Check>();
            Action<string,bool> check=(name,ok)=>checks.Add(new Check{name=name,status=ok?"ok":"error"});
            foreach (var pair in databases)
                check(pair.Key+".sqlite",(string)pair.Value.One("PRAGMA quick_check")["quick_check"]=="ok");
            check("mihomoCore",CoreAlive() && Controller("/version")["version"]!=null);
            check("catalog",Pools().All(p=>!p.stale));
            check("storage",File.Exists(Local("master.dpapi")));
            check("订阅密钥",view.nodes.All(n=>raw.ContainsKey(n.id)));
            check("本机控制端口",Listening(ControllerPort));
            check("订阅刷新",view.subscriptions.All(s=>!s.failed));
            check("检测间隔",view.interval>0);
            check("浏览器绑定",bindings.Keys.All(p=>ports.ContainsKey(p)));
            foreach (var p in Pools().Where(p=>p.enabled)) check(p.Address,Listening(p.port));
            view.checks=checks.ToArray();
        }

        Snapshot Stop()
        {
            if (closed) return view;
            closed=true;
#if M6
            CancelMonitoring();
            FinishCandidate(true);
#endif
            if(timer!=null) timer.Dispose();
            SetApi(false);
            if (sampler!=null) sampler.Dispose();
            if (devices!=null) { devices.Dispose(); view.pending=devices.Count; }
            foreach (var p in sessions.Keys.ToArray()) try { End(p,sessions[p].sessionId); } catch {}
            StopCore();
            foreach (var db in databases.Values) db.Dispose();
            view.@event="stopped";
            return view;
        }
        public void Dispose() { lock(gate) Stop(); }
    }
}
