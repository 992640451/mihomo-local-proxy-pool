using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ProxyPortManager
{
    // Compiled only for the build machine. The private signing key is never
    // linked into the launcher, installer or application payload.
    internal static class Packer
    {
        static RSACryptoServiceProvider SigningKey(string file, bool create)
        {
            var rsa = new RSACryptoServiceProvider(3072,new CspParameters(24) { Flags = CspProviderFlags.CreateEphemeralKey });
            if (File.Exists(file))
                rsa.ImportCspBlob(ProtectedData.Unprotect(File.ReadAllBytes(file),null,DataProtectionScope.CurrentUser));
            else
            {
                if (!create) throw new IOException("未找到签名密钥。");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                var bytes = ProtectedData.Protect(rsa.ExportCspBlob(true),null,DataProtectionScope.CurrentUser);
                using (var stream = new FileStream(file,FileMode.CreateNew,FileAccess.Write)) stream.Write(bytes,0,bytes.Length);
            }
            return rsa;
        }

        static void Main(string[] args)
        {
            using (var rsa = SigningKey(args[1],args[0] == "init"))
            {
                if (args[0] == "init")
                {
                    File.WriteAllBytes(args[2],rsa.ExportCspBlob(false));
                    return;
                }
                string root = Path.GetFullPath(args[2]).TrimEnd('\\') + "\\";
                var info = new Manifest { Target = Package.Target, Version = Package.Parse(args[3]).ToString(),
                    Files = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) };
                using (var payload = new MemoryStream())
                {
                    using (var zip = new ZipArchive(payload,ZipArchiveMode.Create,true))
                    {
                        foreach (var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).OrderBy(s => s,StringComparer.Ordinal))
                        {
                            Layout.Plain(file);
                            string name = file.Substring(root.Length).Replace('\\','/');
                            Package.SafeName(name);
                            if (name.StartsWith("qa/") || name.EndsWith(".dpapi") || name.EndsWith(".sqlite") || name.EndsWith(".env"))
                                throw new IOException("发布目录中包含用户数据。");
                            info.Files.Add(name,Package.Digest(file));
                            var entry = zip.CreateEntry(name,CompressionLevel.Optimal);
                            using (var output = entry.Open())
                            using (var source = File.OpenRead(file)) source.CopyTo(output);
                        }
                    }
                    info.Size = payload.Length;
                    payload.Position = 0;
                    info.Archive = Package.Digest(payload);
                    payload.Position = 0;
                    var manifest = Encoding.UTF8.GetBytes(Package.Json.Serialize(info));
                    var signature = rsa.SignData(manifest,"SHA256");
                    using (var writer = new BinaryWriter(File.Create(args[4])))
                    {
                        writer.Write(Package.Magic);
                        writer.Write(manifest.Length);
                        writer.Write(manifest);
                        writer.Write(signature.Length);
                        writer.Write(signature);
                        payload.CopyTo(writer.BaseStream);
                    }
                    Console.WriteLine("Signed {0} files, {1} bytes",info.Files.Count,info.Size);
                }
            }
        }
    }
}
