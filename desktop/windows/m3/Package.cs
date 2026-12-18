using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace ProxyPortManager
{
    internal sealed class Manifest
    {
        public string Target { get; set; }
        public string Version { get; set; }
        public string Archive { get; set; }
        public long Size { get; set; }
        public Dictionary<string,string> Files { get; set; }
    }

    internal sealed class Package
    {
#if M4
        internal const string Target = "proxy-port-manager/windows-desktop/x64/2";
#else
        internal const string Target = "proxy-port-manager/windows-desktop/x64/1";
#endif
        internal const int Magic = 0x334D5050;
        internal const int Limit = 512 * 1024 * 1024;
        internal static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 4194304 };
        internal Manifest Info { get; private set; }
        byte[] archive;

        internal static void Check(bool ok,string message)
        {
            if (!ok) throw new InvalidDataException(message);
        }

        internal static string Digest(Stream input)
        {
            using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(input));
        }

        internal static string Digest(string file)
        {
            using (var stream = File.OpenRead(file)) return Digest(stream);
        }

        internal static Version Parse(string text)
        {
            Version version;
            Check(Version.TryParse(text,out version) && version.Build >= 0 && version.Revision < 0 &&
                version.ToString() == text, "版本号须为三段数字。");
            return version;
        }

        internal static string SafeName(string name)
        {
            Check(!String.IsNullOrEmpty(name) && name.Length < 220 && !name.Contains("\\"),"无效的包内路径。");
            foreach (var part in name.Split('/'))
                Check(part.Length != 0 && !part.EndsWith(".") && !part.EndsWith(" ") &&
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 &&
                    !Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase),
                    "包内文件名不安全。");
            return name.Replace('/',Path.DirectorySeparatorChar);
        }

        static byte[] ReadBlock(BinaryReader reader,int max)
        {
            int size = reader.ReadInt32();
            Check(size > 0 && size <= max,"更新包头损坏。");
            byte[] data = reader.ReadBytes(size);
            Check(data.Length == size,"更新包不完整。");
            return data;
        }

        internal static Package Read(Stream stream)
        {
            using (var reader = new BinaryReader(stream))
            {
                Check(reader.ReadInt32() == Magic,"请选择 Windows 桌面版 .ppm 更新包。");
                var manifest = ReadBlock(reader,4194304);
                var signature = ReadBlock(reader,1024);
                using (var rsa = new RSACryptoServiceProvider(new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey }))
                using (var key = Assembly.GetExecutingAssembly().GetManifestResourceStream("Publisher.key"))
                using (var buffer = new MemoryStream())
                {
                    key.CopyTo(buffer);
                    rsa.ImportCspBlob(buffer.ToArray());
                    Check(rsa.VerifyData(manifest,"SHA256",signature),"更新签名无效，或签名者不匹配。");
                }
                var m = Json.Deserialize<Manifest>(Encoding.UTF8.GetString(manifest));
                Check(m.Target == Target && m.Files != null && m.Files.Count <= 20000,"更新包平台或协议不受支持。");
                Parse(m.Version);
                Check(m.Size > 0 && m.Size <= Limit && stream.Length - stream.Position == m.Size,"更新包长度不符。");
                var zip = reader.ReadBytes((int)m.Size);
                Check(Digest(new MemoryStream(zip)) == m.Archive,"更新包 SHA-256 摘要不符。");
#if M4
                foreach (string required in new[] { Layout.Exe,"desktop-version.txt","Newtonsoft.Json.dll","YamlDotNet.dll","BouncyCastle.Cryptography.dll","runtime/mihomo.exe","ppm.exe" })
#else
                foreach (string required in new[] { Layout.Exe,"desktop-version.txt","app/worker.mjs","runtime/node.exe","runtime/mihomo.exe" })
#endif
                    Check(m.Files.ContainsKey(required),"桌面应用文件不全。");
                return new Package {Info = m,archive = zip};
            }
        }

        internal void Extract(string root)
        {
            using (var zip = new ZipArchive(new MemoryStream(archive),ZipArchiveMode.Read))
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                long total = 0;
                Check(zip.Entries.Count == Info.Files.Count,"更新文件数量与签名清单不同。");
                foreach (var entry in zip.Entries)
                {
                    string name = entry.FullName;
                    string file = Path.Combine(root,SafeName(name));
                    Check(seen.Add(name) && Info.Files.ContainsKey(name),"更新文件重复或未签名。");
                    Check(entry.Length >= 0 && entry.Length <= Limit && (total += entry.Length) <= Limit,"更新文件过大。");
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    using (var source = entry.Open())
                    using (var output = new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    {
                        source.CopyTo(output);
                        Check(output.Length == entry.Length,"更新文件大小不符。");
                    }
                    Check(Digest(file) == Info.Files[name],"解压后文件摘要验证失败。");
                }
                Check(File.ReadAllText(Path.Combine(root,"desktop-version.txt")).Trim() == Info.Version,"程序版本与更新清单不符。");
            }
        }
    }
}
