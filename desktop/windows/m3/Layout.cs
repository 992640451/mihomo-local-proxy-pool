using System;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace ProxyPortManager
{
    internal sealed class Release
    {
        public string Id { get; set; }
        public string Version { get; set; }
        public string ProfileHash { get; set; }
        public string ProgramHash { get; set; }
    }

    internal sealed class Activation
    {
        public Release Current { get; set; }
        public Release Previous { get; set; }
        public string InstallDirectory { get; set; }
        public string PreviousDirectory { get; set; }
    }

    // User data and the activation record never move with the program.
    // Version and profile names always come from validated identifiers.
    internal static class Layout
    {
        internal const string Product = "Proxy Port Manager";
        // Keep the original data identity so reinstalls can reopen encrypted profiles.
#if M4
        internal const string StorageName = "Proxy Port Manager M4";
        internal const string Stage = "M4";
#else
        internal const string StorageName = Product;
        internal const string Stage = "M3";
#endif
        internal const string Exe = "ProxyPortManager.exe";
        static readonly string Local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        internal static readonly string Test = Environment.GetEnvironmentVariable("PPM_SETUP_TEST_ID");
        internal static readonly bool Sandbox = !String.IsNullOrEmpty(Test);
        internal static readonly string Home = Sandbox ? Path.Combine(Local,StorageName,"qa-" + Stage.ToLowerInvariant(),Identifier(Test)) : Local;
        internal static readonly string Data = Path.Combine(Home,StorageName,"desktop-" + Stage.ToLowerInvariant());
        internal static readonly string Pointer = Path.Combine(Data,"activation.json");
        internal static readonly string Pending = Path.Combine(Data,"staging.txt");
        internal static readonly string DefaultInstall = Path.Combine(Home,"Programs",Product);
        static readonly string LegacyInstall = Path.Combine(Home,"Programs",StorageName);
        internal static string SuggestedInstall
        {
            get { return Same(Install,LegacyInstall) ? DefaultInstall : Install; }
        }
        static string install;
        internal static string Install
        {
            get { return install ?? (install=Normalize(Read().InstallDirectory ?? LegacyInstall)); }
        }
        internal static void UseDirectory(string path) { install=Normalize(path); }
        internal static string Launcher { get { return Path.Combine(Install,Exe); } }
        internal static string Versions { get { return Path.Combine(Install,"versions"); } }
        internal static readonly string Profiles = Path.Combine(Data,"profiles");
        internal static readonly string Instance = @"Local\ProxyPortManager.Windows." + Stage + Test;
        internal static bool Same(string a,string b)
        {
            return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        }
        internal static bool Below(string path,string parent)
        {
            return path.StartsWith(parent.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
        }
        static bool InSandbox(string path)
        {
            if(Below(path,Home))return true;
            // Optional second drive for the installer fixture. Require a per-run
            // directory inside the project's ignored test output.
            var alternate=Environment.GetEnvironmentVariable("PPM_SETUP_TEST_DRIVE_ROOT");
            if(String.IsNullOrEmpty(alternate))return false;
            var root=Path.GetFullPath(alternate).TrimEnd('\\');
            return root.EndsWith(@"\.artifacts\windows-m7\wizard-review\"+Test,StringComparison.OrdinalIgnoreCase)
                && Below(path,root);
        }
        internal static string Normalize(string value)
        {
            string path=(value??"").Trim().Replace('/','\\');
            if(path.Length<4 || !Char.IsLetter(path[0]) || path[1]!=':' || path[2]!='\\' ||
                path.IndexOf(':',2)>=0 || path.IndexOfAny(new[]{'*','?','"','<','>','|'})>=0)
                throw new IOException("请选择本地磁盘上的完整文件夹路径，例如 D:\\Apps\\Proxy Port Manager。");
            path=Path.GetFullPath(path).TrimEnd('\\');
            if(path.Length<4 || path.Length>135 || Same(path,Data) || Below(Data,path) || Below(path,Data)
                || (Sandbox && !InSandbox(path)))
                throw new IOException("请使用独立的程序目录，不能选择磁盘根目录、用户数据目录或过长的路径。");
            foreach(string part in path.Substring(3).Split('\\'))
                if(part.EndsWith(" ") || part.EndsWith("."))throw new IOException("目录名不能以空格或句点结尾。");
            return path;
        }

        internal static string Identifier(string id)
        {
            Guid parsed;
            if (!Guid.TryParseExact(id,"N",out parsed)) throw new InvalidDataException("版本目录标识无效。");
            return parsed.ToString("N");
        }

        internal static string Files(Release r) { return Path.Combine(Versions,Identifier(r.Id)); }
        internal static string Profile(Release r) { return Path.Combine(Profiles,Identifier(r.Id)); }

        internal static Activation Read()
        {
            if (!File.Exists(Pointer)) return new Activation();
            var data = new JavaScriptSerializer().Deserialize<Activation>(File.ReadAllText(Pointer));
            Identifier(data.Current.Id);
            if (data.Previous != null) Identifier(data.Previous.Id);
            return data;
        }

        internal static void Commit(Activation state)
        {
            string temp = Pointer + "." + Guid.NewGuid().ToString("N");
            var bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(state));
            using (var stream = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                stream.Write(bytes,0,bytes.Length);
                stream.Flush(true);
            }
            if (File.Exists(Pointer)) File.Replace(temp,Pointer,null);
            else File.Move(temp,Pointer);
        }

        internal static void Plain(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("安装和备份不支持符号链接或目录联接。");
        }

        internal static void Ensure(string path)
        {
            Directory.CreateDirectory(path);
            Plain(path);
        }
    }
}
