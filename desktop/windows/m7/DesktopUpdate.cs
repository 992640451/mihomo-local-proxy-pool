using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ProxyPortManager
{
    // GitHub supplies discovery and checksums. Only the embedded publisher key
    // can authorize installation, including when reusing a cached package.
    internal sealed class DesktopUpdate
    {
        internal const string Releases = "https://github.com/992640451/mihomo-local-proxy-pool/releases";
        const string TagPrefix = Releases + "/tag/v";
        const string Raw = "https://raw.githubusercontent.com/992640451/mihomo-local-proxy-pool/v";
        const int DownloadLimit = Package.Limit + 5 * 1024 * 1024;
        internal readonly string Version;
        internal readonly string Notes;
        internal readonly string Digest;
        internal string FileName { get { return "ProxyPortManager-" + Version + ".ppm"; } }
        string DownloadRoot { get { return Releases + "/download/v" + Version + "/"; } }

        internal DesktopUpdate(string version, string notes, string digest)
        {
            Package.Parse(version);
            Version = version;
            Notes = notes;
            Digest = digest;
        }

        internal static string ParseLatest(string location)
        {
            if (location == null || !location.StartsWith(TagPrefix, StringComparison.Ordinal))
                throw new InvalidDataException("无法识别 GitHub 正式版地址。");
            var version = location.Substring(TagPrefix.Length);
            Package.Parse(version);
            return version;
        }

        internal static string ReleaseNotes(string text, string version)
        {
            var start = "## [" + version + "]";
            var lines = text.Replace("\r", "").Split('\n');
            var section = lines.SkipWhile(line => line != start && !line.StartsWith(start + " - ", StringComparison.Ordinal))
                .Skip(1).TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal));
            var notes = String.Join("\n", section).Trim();
            return notes.Length > 6000 ? notes.Substring(0,6000) + "…" : notes;
        }

        internal static string Checksum(string sums, string version)
        {
            var name = "ProxyPortManager-" + version + ".ppm";
            var matches = sums.Replace("\r","").Split('\n').Where(line =>
                line.Length == 66 + name.Length && line.EndsWith("  " + name, StringComparison.Ordinal) &&
                Regex.IsMatch(line, "^[0-9a-f]{64}  ")).ToArray();
            if (matches.Length != 1) throw new InvalidDataException("此版本暂无可核对的 Windows 桌面更新包。");
            return matches[0].Substring(0,64);
        }

        static HttpWebRequest Request(string address)
        {
            var request = (HttpWebRequest)WebRequest.Create(address);
            request.AllowAutoRedirect = false;
            request.UserAgent = "ProxyPortManager-Desktop";
            request.Timeout = request.ReadWriteTimeout = 15000;
            request.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            return request;
        }

        internal static bool IsAssetHost(Uri uri)
        {
            return uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
                uri.UserInfo.Length == 0 && (uri.Host == "release-assets.githubusercontent.com" ||
                uri.Host == "objects.githubusercontent.com");
        }

        static void Fetch(string address, Stream output, int limit, CancellationToken token, Action<int> progress)
        {
            for (int hop = 0; hop < 3; hop++)
            {
                token.ThrowIfCancellationRequested();
                var request = Request(address);
                using (token.Register(request.Abort))
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    if (status == 302 || status == 307 || status == 301)
                    {
                        Uri next;
                        if (!Uri.TryCreate(response.Headers["Location"], UriKind.Absolute, out next) || !IsAssetHost(next))
                            throw new InvalidDataException("更新下载地址不受支持。");
                        address = next.AbsoluteUri;
                        continue;
                    }
                    if (status != 200 || response.ContentLength > limit)
                        throw new InvalidDataException("下载响应或文件大小异常。");
                    using (var input = response.GetResponseStream())
                    {
                        var buffer = new byte[65536];
                        int count, total = 0, last = -1;
                        while ((count = input.Read(buffer,0,buffer.Length)) != 0)
                        {
                            token.ThrowIfCancellationRequested();
                            total += count;
                            if (total > limit) throw new InvalidDataException("下载超过大小限制。");
                            output.Write(buffer,0,count);
                            if (progress != null && response.ContentLength > 0)
                            {
                                int percent = (int)(100L * total / response.ContentLength);
                                if (percent != last) { last = percent; progress(percent); }
                            }
                        }
                        if (total == 0 || (response.ContentLength >= 0 && total != response.ContentLength))
                            throw new InvalidDataException("下载不完整，请重试。");
                    }
                    return;
                }
            }
            throw new InvalidDataException("下载重定向过多。");
        }

        static string ReadText(string address, CancellationToken token)
        {
            using (var data = new MemoryStream())
            {
                Fetch(address, data, 1024 * 1024, token, null);
                return Encoding.UTF8.GetString(data.ToArray());
            }
        }

        internal static DesktopUpdate Check(string current, CancellationToken token)
        {
            // The public redirect also works when anonymous API quotas are exhausted.
            string version;
            var request = Request(Releases + "/latest");
            using (token.Register(request.Abort))
            using (var response = (HttpWebResponse)request.GetResponse())
                version = ParseLatest(response.Headers["Location"]);
            string digest = null;
            if (Package.Parse(version) > Package.Parse(current))
                digest = Checksum(ReadText(Releases + "/download/v" + version + "/SHA256SUMS.txt",token),version);
            string notes = "";
            try { notes = ReleaseNotes(ReadText(Raw + version + "/CHANGELOG.md",token),version); }
            catch (WebException e) { if (e.Response != null) e.Response.Close(); }
            catch (InvalidDataException) { /* The release link remains available without inline notes. */ }
            catch (IOException) {}
            token.ThrowIfCancellationRequested();
            return new DesktopUpdate(version, notes, digest);
        }

        internal void Validate(string path)
        {
            Layout.Plain(path);
            using (var file = File.OpenRead(path))
            using (var sha = SHA256.Create())
            {
                Package.Check(file.Length <= DownloadLimit, "更新包过大。");
                var hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-","");
                Package.Check(String.Equals(Digest, hash, StringComparison.OrdinalIgnoreCase), "文件校验失败，请重新下载。");
                file.Position = 0;
                Package.Check(Package.Read(file).Info.Version == Version, "签名版本与正式版本不一致。");
            }
        }

        internal string Stage(string folder, CancellationToken token, Action<int> progress, bool allowDownload)
        {
            token.ThrowIfCancellationRequested();
            Layout.Ensure(folder);
            var path = Path.Combine(folder, FileName);
            if (File.Exists(path))
            {
                try { Validate(path); return path; }
                catch (InvalidDataException)
                {
                    File.Delete(path);
                    if (!allowDownload) throw;
                }
            }
            if (!allowDownload) return null;
            string temp = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".part");
            try
            {
                using (var file = new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    Fetch(DownloadRoot + FileName, file, DownloadLimit, token, progress);
                token.ThrowIfCancellationRequested();
                Validate(temp);
                token.ThrowIfCancellationRequested();
                File.Move(temp,path);
                return path;
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
    }
}
