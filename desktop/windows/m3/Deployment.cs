using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace ProxyPortManager
{
    internal static class Deployment
    {
        static readonly string RegistryPath = Layout.Sandbox ?
            @"Software\ProxyPortManagerQA\" + Layout.Test :
            @"Software\Microsoft\Windows\CurrentVersion\Uninstall\ProxyPortManager.Desktop" +
            (Layout.Stage == "M4" ? ".M4" : "");
        static IEnumerable<string> ShortcutPaths(string name=Layout.Product)
        {
            yield return Path.Combine(Layout.Sandbox ? Layout.Home :
                Environment.GetFolderPath(Environment.SpecialFolder.Programs),name+".lnk");
#if M4
            string desktop=Layout.Sandbox ? Path.Combine(Layout.Home,"Desktop") :
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!String.IsNullOrEmpty(desktop)) yield return Path.Combine(desktop,name+".lnk");
#endif
        }
        static bool LegacyRegistration()
        {
            using(var key=Registry.CurrentUser.OpenSubKey(RegistryPath))
                return key!=null && (string)key.GetValue("DisplayName")==Layout.StorageName;
        }
        const string Marker = ".ppm-desktop-1";
        static readonly string Pending = Layout.Pending;

        internal static bool Installed()
        {
            return File.Exists(Layout.Launcher) && Owned(Layout.Install);
        }

        // Do not follow junctions, including those hidden below a profile.
        static IEnumerable<string> Walk(string directory)
        {
            Layout.Plain(directory);
            foreach (var path in Directory.GetFileSystemEntries(directory).OrderBy(p => p,StringComparer.Ordinal))
            {
                Layout.Plain(path);
                yield return path;
                if (Directory.Exists(path))
                    foreach (var child in Walk(path)) yield return child;
            }
        }

        internal static string Inventory(string root, string copyTo = null)
        {
            var record = new StringBuilder();
            foreach (var file in Walk(root))
            {
                string relative = file.Substring(root.Length+1);
                bool folder = Directory.Exists(file);
                if (copyTo != null)
                {
                    string target = Path.Combine(copyTo,relative);
                    if (folder) Directory.CreateDirectory(target);
                    else File.Copy(file,target,false);
                }
                record.Append(relative).Append('\0').Append(folder ? "/" : Package.Digest(file)).Append('\n');
            }
            return Package.Digest(new MemoryStream(Encoding.UTF8.GetBytes(record.ToString())));
        }

        static void RemoveOwnedDirectory(string parent, string id)
        {
            string root = Path.Combine(parent, Layout.Identifier(id));
            if (!Directory.Exists(root)) return;
            Layout.Plain(parent);
            var items = Walk(root).ToArray();
            foreach (var item in items.Reverse())
            {
                if (Directory.Exists(item)) Directory.Delete(item);
                else File.Delete(item);
            }
            Directory.Delete(root);
        }

        // Only an in-place repair can carry a disabled cleanup request forward.
        // Return its digest so the installer can check the journal after startup probing.
        static string VerifyProfile(Release release, bool preserveCleanup=false)
        {
            string dir = Layout.Profile(release);
            Layout.Plain(dir);
            var lockFile = Path.Combine(dir,"profile.lock");
            if (File.Exists(lockFile))
                using (File.Open(lockFile,FileMode.Open,FileAccess.ReadWrite,FileShare.None)) {}
            var deviceFile = Path.Combine(dir,"devices.json");
            if (!File.Exists(deviceFile)) return null;
            var state = Package.Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(deviceFile));
            var bindings = (Dictionary<string,object>)state["bindings"];
            bool pending=false;
            foreach (var row in bindings.Values.Cast<Dictionary<string,object>>())
            {
                string phase=(string)row["phase"];
                if(phase=="disconnected")continue;
                object enabled;
                Package.Check(preserveCleanup && Object.Equals(state["version"],1) && phase=="disconnecting" &&
                    row.TryGetValue("enabled",out enabled) && Object.Equals(enabled,false),
                    "仍有设备等待恢复，请打开当前版本完成断开后再试。");
                pending=true;
            }
            return pending ? Package.Digest(deviceFile) : null;
        }

        static void CheckProgram(Release release)
        {
            Package.Check(Inventory(Layout.Files(release)) == release.ProgramHash,
                "原程序文件有变化，不能使用此版本。");
        }

        static void Probe(string code)
        {
            using (var process = Process.Start(new ProcessStartInfo(Path.Combine(code,Layout.Exe),"--check-install") {
                UseShellExecute=false,WorkingDirectory=code,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden
            }))
            {
                if (!process.WaitForExit(90000))
                {
                    process.Kill();
                    process.WaitForExit();
                    throw new IOException("新版本启动检查超时，未切换。");
                }
                Package.Check(process.ExitCode == 0,"启动检查未通过。请检查端口占用、本机数据和内核，原数据未被替换。");
            }
        }

        internal static void EnsureIdle()
        {
            Mutex app;
            if (Mutex.TryOpenExisting(Layout.Instance,out app))
            {
                app.Dispose();
                throw new IOException("请先从托盘退出当前桌面应用。");
            }
        }

        static bool Owned(string path)
        {
            var marker=Path.Combine(path,Marker);
            if(!File.Exists(marker))return false;
            Layout.Plain(path);
            Layout.Plain(marker);
            return File.ReadAllText(marker)=="Proxy Port Manager/1";
        }

        internal static bool HasInstallation { get { return Owned(Layout.Install); } }
        internal static bool HasDesktop { get { return ShortcutPaths(LegacyRegistration()?Layout.StorageName:Layout.Product).Skip(1).Any(File.Exists); } }

        static void CheckParents(string path)
        {
            for(var folder=new DirectoryInfo(path);folder!=null;folder=folder.Parent)
                if(folder.Exists)Layout.Plain(folder.FullName);
        }

        internal static string ValidateDestination(string value)
        {
            var folder=Layout.Normalize(value);
            var drive=new DriveInfo(Path.GetPathRoot(folder));
            Package.Check(drive.IsReady && drive.DriveType==DriveType.Fixed,"请选择本机固定磁盘上的文件夹。");
            CheckParents(folder);
            Package.Check(!File.Exists(folder),"目标路径是一个文件，请选择文件夹。");
            if(Layout.Same(folder,Layout.Install) && HasInstallation)return Layout.Install;
            if(HasInstallation)Package.Check(!Layout.Below(folder,Layout.Install) && !Layout.Below(Layout.Install,folder),
                "新目录不能位于现有程序目录内，也不能包含现有程序目录。");
            Package.Check(!Directory.Exists(folder) || !Directory.EnumerateFileSystemEntries(folder).Any(),
                "目标文件夹已有其他文件，请新建一个空文件夹或使用当前安装目录。");
            return folder;
        }

        static void RemoveEmpty(string folder)
        {
            if(Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())Directory.Delete(folder);
        }

        // Journal columns: slot, operation, target, origin, copied rollback slot, desktop link, legacy name.
        // A two-line journal from the original installer remains recoverable.
        internal static void RecoverInterrupted()
        {
            if(!File.Exists(Pending))return;
            EnsureIdle();
            Layout.Plain(Layout.Data);
            var state=Layout.Read();
            var parts=File.ReadAllLines(Pending);
            var id=Layout.Identifier(parts[0]);
            var origin=parts.Length>=4?Layout.Normalize(parts[3]):Layout.Install;
            var target=parts.Length>=3?Layout.Normalize(parts[2]):origin;
            bool fresh=parts[1]=="install";
            bool moving=!fresh && !Layout.Same(origin,target);
            bool committed=state.Current!=null && state.Current.Id==id;
            Package.Check(Layout.Same(Layout.Install,committed?target:origin),"维护记录与当前安装目录不一致。");
            CheckParents(target);
            CheckParents(origin);
            string launcher=Path.Combine(target,Layout.Exe);
            string previous=launcher+"."+id+".bak";
            var versions=Path.Combine(target,"versions");
            if(!committed)
            {
                Package.Check(state.Previous==null || state.Previous.Id!=id,"恢复记录与备份冲突。");
                RemoveOwnedDirectory(versions,id);
                RemoveOwnedDirectory(Layout.Profiles,id);
                if(moving && parts.Length>=5 && parts[4]!="")RemoveOwnedDirectory(versions,parts[4]);
                if(File.Exists(previous))File.Replace(previous,launcher,null);
                if(fresh || moving)
                {
                    if(Owned(target))
                    {
                        if(fresh)Unregister(target);
                        File.Delete(launcher);
                        File.Delete(Path.Combine(target,Marker));
                    }
                    RemoveEmpty(versions);
                }
                if(!fresh && state.Current!=null && Installed())
                {
                    if(parts.Length>=6)Register(state.Current.Version,origin,parts[5]=="1",target,parts.Length<7 || parts[6]=="1");
                    else Register(state.Current.Version,origin,null,origin);
                }
            }
            else
            {
                File.Delete(previous);
                if(moving && Owned(origin))Retire(origin);
            }
            File.Delete(launcher+"."+id+".new");
            if(parts.Length==2 && fresh)File.Delete(launcher+".new");
            if(!committed && (fresh || moving))RemoveEmpty(target);
            File.Delete(Pending);
        }

        // A new slot contains BOTH code and data. The old slot stays frozen.
        // The final, atomic pointer replacement is the only commit operation.
        internal static string Switch(Package package, bool install, Action<string> status,
            string prepared=null,string expectedHash=null,Action validate=null,string destination=null,bool? desktop=null)
        {
            EnsureIdle();
            string origin=Layout.Install;
            bool fresh=!HasInstallation;
            Package.Check(install || Installed(),"未找到有效的桌面安装。");
            var state = Layout.Read();
            var current = state.Current;
            bool migrate=prepared!=null;
            if(migrate) Package.Check(!install && package==null && current!=null && validate!=null,"迁移参数无效。");
            bool rollback = package == null && !migrate;
            var source = rollback ? state.Previous : current;
            bool repair=false;
            if(!fresh)Package.Check(current!=null,"无法读取本机版本记录，请检查用户数据目录。");
            if (current != null)
            {
                if (!install && !rollback) CheckProgram(current);
                if (!rollback && !migrate)
                {
                    var order = Package.Parse(package.Info.Version).CompareTo(Package.Parse(current.Version));
                    repair=install && order==0 && !fresh;
                    Package.Check(order>0 || (install && order==0),"更新版本必须高于当前版本。请使用较新的安装包，或在应用内选择回退版本。");
                    if(install && !fresh && !repair)CheckProgram(current);
                }
            }
            if (rollback)
            {
                Package.Check(source != null,"尚无可回退版本。");
                CheckProgram(source);
                Package.Check(Inventory(Layout.Profile(source)) == source.ProfileHash,"回退点的数据校验未通过。");
            }
            var candidate = new Release {Id = Guid.NewGuid().ToString("N"),
                Version = rollback || migrate ? source.Version : package.Info.Version};
            // Releases before adjustable paths must run from their original directory after a rollback.
            string target=ValidateDestination(rollback ? state.PreviousDirectory??origin : destination??(install?Layout.SuggestedInstall:origin));
            bool moving=!fresh && !Layout.Same(origin,target);
            string cleanupDigest=current==null ? null : VerifyProfile(current,repair && !moving);
            Release backup=rollback || fresh ? null : repair ? state.Previous : current;
            string backupPath=backup==null?null:repair?state.PreviousDirectory??origin:origin;
            if(moving && backup!=null)CheckProgram(backup);
            var versions=Path.Combine(target,"versions");
            string code=Path.Combine(versions,candidate.Id),data=Layout.Profile(candidate);
            long profileSize=source==null?0:Walk(Layout.Profile(source)).Where(File.Exists).Sum(f=>new FileInfo(f).Length);
            if(migrate)profileSize+=Walk(prepared).Where(File.Exists).Sum(f=>new FileInfo(f).Length);
            var programDisk=new DriveInfo(Path.GetPathRoot(code));
            var dataDisk=new DriveInfo(Path.GetPathRoot(data));
            Package.Check(programDisk.AvailableFreeSpace>640L*1024*1024+(Layout.Same(programDisk.Name,dataDisk.Name)?profileSize:0)
                && dataDisk.AvailableFreeSpace>profileSize,"程序盘或数据盘剩余空间不足。");
            if(install || moving)CheckShortcuts(origin);
            Layout.Ensure(target);
            Layout.Ensure(versions);
            Layout.Ensure(Layout.Data);
            Layout.Ensure(Layout.Profiles);
            string preparing=Pending+".new";
            File.WriteAllLines(preparing,new[]{candidate.Id,fresh?"install":"update",target,origin,
                moving && backup!=null?backup.Id:"",HasDesktop?"1":"0",LegacyRegistration()?"1":"0"});
            File.Move(preparing,Pending);
            try
            {
                Layout.Ensure(code);
                Layout.Ensure(data);
                status("正在备份并核对本机数据…");
                if (current != null) current.ProfileHash = Inventory(Layout.Profile(current));
                if(migrate)
                {
                    Package.Check(Inventory(prepared,data)==expectedHash && Inventory(data)==expectedHash,"候选数据已变化。");
                }
                else if (source != null)
                {
                    string before = Inventory(Layout.Profile(source),data);
                    Package.Check(before == source.ProfileHash && Inventory(data) == before,"数据副本不一致。");
                }
                status("正在准备程序并核对所有文件…");
                if (rollback || migrate)
                {
                    Inventory(Layout.Files(source),code);
                    Package.Check(Inventory(code) == source.ProgramHash,"回退程序校验失败。");
                }
                else package.Extract(code);
                candidate.ProgramHash = Inventory(code);
                status("正在启动内核，检查数据库和代理端口…");
                Probe(code);
                if(cleanupDigest!=null)
                    Package.Check(Package.Digest(Path.Combine(data,"devices.json"))==cleanupDigest,
                        "设备待清理记录发生变化，已取消修复安装。");
                Package.Check(Inventory(code)==candidate.ProgramHash,"候选程序在检查期间发生变化。");
                if(moving && backup!=null){
                    var copy=Path.Combine(versions,Layout.Identifier(backup.Id));
                    Layout.Ensure(copy);
                    Package.Check(Inventory(Layout.Files(backup),copy)==backup.ProgramHash &&
                        Inventory(copy)==backup.ProgramHash,"回退版本复制失败。");
                }
                if (rollback)
                {
                    // Opening SQLite and Mihomo can update timestamps and caches.
                    // Commit the exact archived files, not the trial run's copy.
                    RemoveOwnedDirectory(Layout.Profiles,candidate.Id);
                    Layout.Ensure(data);
                    Inventory(Layout.Profile(source),data);
                    Package.Check(Inventory(data) == source.ProfileHash,"还原后的文件校验失败。");
                }
                if (current != null)
                    Package.Check(Inventory(Layout.Profile(current)) == current.ProfileHash,"原数据已变化，请重试。");
                status("正在保存当前版本…");
                if(migrate)validate();
                if(install || moving)WriteLauncher(target,origin,candidate.Id,install);
                Register(candidate.Version,target,install || moving ? desktop??(fresh || HasDesktop) : (bool?)null,origin);
                Layout.Commit(new Activation{Current=candidate,Previous=backup,
                    InstallDirectory=target,PreviousDirectory=backupPath});
            }
            catch
            {
                RecoverInterrupted();
                throw;
            }
            Layout.UseDirectory(target);
            try{RecoverInterrupted();}
            catch(IOException){status("已完成安装，旧程序文件将在下次启动时清理。");}
            catch(UnauthorizedAccessException){status("已完成安装，请检查旧目录权限。");}
            return candidate.Version;
        }

        static void WriteLauncher(string target,string origin,string id,bool setup)
        {
            string file=Path.Combine(target,Layout.Exe);
            string temp=file+"."+id+".new";
            using(var source=setup?Assembly.GetExecutingAssembly().GetManifestResourceStream("Launcher.exe"):
                (Stream)File.OpenRead(Path.Combine(origin,Layout.Exe)))
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
                source.CopyTo(output);
            if(!Owned(target))
            {
                using(var marker=new StreamWriter(new FileStream(Path.Combine(target,Marker),FileMode.CreateNew,FileAccess.Write)))
                    marker.Write("Proxy Port Manager/1");
            }
            if(File.Exists(file))File.Replace(temp,file,file+"."+id+".bak");
            else File.Move(temp,file);
        }

        static bool OurLink(string path,string folder)
        {
            dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            dynamic link=shell.CreateShortcut(path);
            return Layout.Same((string)link.TargetPath,Path.Combine(folder,Layout.Exe));
        }

        static void CheckShortcuts(string origin)
        {
            foreach(string path in ShortcutPaths().Where(File.Exists))
                Package.Check(OurLink(path,origin),"已有其他应用的同名快捷方式，请先更名。\n"+path);
        }

        static void Register(string version,string folder,bool? desktop,string previous,bool legacy=false)
        {
            string name=legacy?Layout.StorageName:Layout.Product;
            string launcher=Path.Combine(folder,Layout.Exe);
            if(desktop.HasValue)
            {
                dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
                bool startMenu=true;
                foreach(string path in ShortcutPaths(name))
                {
                    bool create=startMenu || desktop.Value;
                    startMenu=false;
                    if(File.Exists(path) && !OurLink(path,previous) && !OurLink(path,folder))continue;
                    if(!create){File.Delete(path);continue;}
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    dynamic link=shell.CreateShortcut(path);
                    link.TargetPath=launcher;
                    link.WorkingDirectory=folder;
                    link.IconLocation=launcher+",0";
                    link.Save();
                }
#if M4
                // Only retire old shortcuts that target this installation.
                var obsolete=legacy?Layout.Product:Layout.StorageName;
                foreach(var path in ShortcutPaths(obsolete).Where(File.Exists))
                    if(OurLink(path,previous) || OurLink(path,folder))File.Delete(path);
#endif
            }
            using (var key = Registry.CurrentUser.CreateSubKey(RegistryPath))
            {
                key.SetValue("DisplayName",name);
                key.SetValue("DisplayVersion",version);
                key.SetValue("DisplayIcon",launcher);
                key.SetValue("InstallLocation",folder);
                key.SetValue("UninstallString","\"" + launcher + "\" --uninstall");
                key.SetValue("NoModify",1);
                key.SetValue("NoRepair",1);
            }
        }

        static void Unregister(string folder)
        {
            Registry.CurrentUser.DeleteSubKeyTree(RegistryPath,false);
            foreach(var path in ShortcutPaths().Concat(ShortcutPaths(Layout.StorageName)).Distinct().Where(File.Exists))
                if(OurLink(path,folder))File.Delete(path);
        }

        static void Retire(string folder)
        {
            CheckParents(folder);
            Package.Check(Owned(folder),"未找到本应用的安装标记。");
            string versions=Path.Combine(folder,"versions");
            if(Directory.Exists(versions)){
                Layout.Plain(versions);
                foreach(string dir in Directory.GetDirectories(versions)){
                    Guid slot;
                    if(!Guid.TryParseExact(Path.GetFileName(dir),"N",out slot) ||
                        !File.Exists(Path.Combine(dir,Layout.Exe)) || !File.Exists(Path.Combine(dir,"desktop-version.txt")))continue;
                    RemoveOwnedDirectory(versions,slot.ToString("N"));
                }
                RemoveEmpty(versions);
            }
            string launcher=Path.Combine(folder,Layout.Exe);
            if(Layout.Same(launcher,Assembly.GetExecutingAssembly().Location))
            {
                string temp=Path.Combine(Layout.Sandbox?Layout.Home:Path.GetTempPath(),"ppm-uninstalled-"+Guid.NewGuid().ToString("N")+".exe");
                File.Move(launcher,temp);
            }
            else File.Delete(launcher);
            File.Delete(Path.Combine(folder,Marker));
            RemoveEmpty(folder);
        }

        internal static void Uninstall()
        {
            EnsureIdle();
            Package.Check(Installed(),"未找到本应用的安装标记。");
            VerifyProfile(Layout.Read().Current);
            Retire(Layout.Install);
            Unregister(Layout.Install);
        }

        internal static void Open()
        {
            var release = Layout.Read().Current;
            Package.Check(Installed() && release != null,"未找到有效的桌面安装。");
            string dir = Layout.Files(release);
            Layout.Plain(dir);
            using (var child = Process.Start(new ProcessStartInfo(Path.Combine(dir,Layout.Exe)) {
                WorkingDirectory = dir,UseShellExecute = false
            }))
            {
                try { child.WaitForInputIdle(8000); } catch (InvalidOperationException) {}
            }
        }
    }
}
