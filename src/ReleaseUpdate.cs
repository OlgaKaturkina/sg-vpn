using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class ReleaseUpdate
{
    internal const string AssetName = "SGVpn-Setup-x64.exe";
    private const string Repo = "OlgaKaturkina/sg-vpn";
    private const string Github = "https://github.com/" + Repo + "/releases/";
    private const string LatestApi = "https://api.github.com/repos/" + Repo + "/releases/latest";
    private const string LatestPage = Github + "latest";
    private const string ApiAccept = "application/vnd.github+json";
    private const string PageAccept = "text/html";
    private const int MaxMetadata = 256 * 1024;
    private const int MaxInstaller = 128 * 1024 * 1024;
    internal static readonly string UpdatesDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SG VPN Public", "Updates");
    internal static readonly Version InstalledVersion = Version.Parse(((AssemblyFileVersionAttribute)
        Attribute.GetCustomAttribute(typeof(ReleaseUpdate).Assembly, typeof(AssemblyFileVersionAttribute))).Version);

    internal readonly Version Version;
    internal readonly Uri DownloadUri;
    private readonly long? size;
    private readonly string digest;

    private ReleaseUpdate(Version version, Uri downloadUri, long? size, string digest)
    {
        Version = version;
        DownloadUri = downloadUri;
        this.size = size;
        this.digest = digest;
    }

    internal static async Task<ReleaseUpdate> Check(string proxy, CancellationToken token, Version installed = null,
        ConnectionLog log = null)
    {
        installed = installed ?? InstalledVersion;
        if (log != null) log.Step("Последний релиз через GitHub API");
        try
        {
            string json = await ReadMetadata(new Uri(LatestApi), proxy, ApiAccept, token).ConfigureAwait(false);
            return Parse(json, installed);
        }
        catch (WebException error)
        {
            var response = error.Response as HttpWebResponse;
            if (response == null || (response.StatusCode != HttpStatusCode.Forbidden && (int)response.StatusCode != 429))
                throw;
            using (response)
                if (log != null)
                    log.Fail(response.Headers["X-RateLimit-Remaining"] == "0" ? "Лимит запросов GitHub API исчерпан." :
                        "GitHub API отклонил запрос.", error);
        }

        if (log != null) log.Step("Последний релиз через страницу GitHub Releases");
        string tag = await ReadPublicTag(proxy, token).ConfigureAwait(false);
        Version offered = ParseTag(tag);
        if (offered.CompareTo(installed) <= 0) return null;
        if (log != null) log.Step("Контрольная сумма установщика на странице GitHub Releases");
        string assets = await ReadMetadata(new Uri(Github + "expanded_assets/" + tag), proxy, PageAccept, token)
            .ConfigureAwait(false);
        return ParsePublicAsset(assets, tag);
    }

    private static async Task<string> ReadMetadata(Uri uri, string proxy, string accept, CancellationToken token)
    {
        using (var buffer = new MemoryStream())
        {
            await Transfer(uri, proxy, buffer, MaxMetadata, accept, false, TimeSpan.FromSeconds(20), token)
                .ConfigureAwait(false);
            return Encoding.UTF8.GetString(buffer.ToArray());
        }
    }

    private static async Task<string> ReadPublicTag(string proxy, CancellationToken token)
    {
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            deadline.Token.ThrowIfCancellationRequested();
            var location = new Uri(LatestPage);
            var request = CreateRequest(location, proxy, PageAccept);
            using (deadline.Token.Register(request.Abort))
            using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
            {
                Uri latest;
                if (!IsRedirect(response.StatusCode) ||
                    !Uri.TryCreate(location, response.Headers[HttpResponseHeader.Location], out latest))
                    throw InvalidRelease();
                return GetPublicTag(latest);
            }
        }
    }

    internal static string GetPublicTag(Uri latest)
    {
        const string prefix = Github + "tag/";
        if (!latest.AbsoluteUri.StartsWith(prefix, StringComparison.Ordinal)) throw InvalidRelease();
        string tag = latest.AbsoluteUri.Substring(prefix.Length);
        ParseTag(tag);
        return tag;
    }

    internal static ReleaseUpdate ParsePublicAsset(string html, string tag)
    {
        Version version = ParseTag(tag);
        var download = new Uri(Github + "download/" + tag + "/" + AssetName);
        string href = @"\shref\s*=\s*""" + Regex.Escape(download.AbsolutePath) + @"""";
        var rows = Regex.Matches(html, @"<li\b[^>]*>.*?</li\s*>", RegexOptions.Singleline);
        Match item = null;
        foreach (Match row in rows)
        {
            if (!Regex.IsMatch(row.Value, href, RegexOptions.CultureInvariant)) continue;
            if (item != null) throw InvalidRelease();
            item = row;
        }
        if (item == null) throw InvalidRelease();
        var digests = Regex.Matches(item.Value, @"<clipboard-copy\b[^>]*\svalue\s*=\s*""sha256:([a-fA-F0-9]{64})""");
        if (digests.Count != 1) throw InvalidRelease();
        // GitHub displays a rounded size here. Enforce the global cap and verify the exact SHA-256.
        return new ReleaseUpdate(version, download, null, digests[0].Groups[1].Value);
    }

    internal static ReleaseUpdate Parse(string json, Version installed)
    {
        GithubRelease release;
        try { release = new JavaScriptSerializer { MaxJsonLength = MaxMetadata, RecursionLimit = 32 }.Deserialize<GithubRelease>(json); }
        catch (ArgumentException) { throw InvalidRelease(); }
        catch (InvalidOperationException) { throw InvalidRelease(); }
        if (release == null) throw InvalidRelease();
        Version offered = ParseTag(release.tag_name);
        if (release.draft || release.prerelease || offered.CompareTo(installed) <= 0) return null;

        var assets = (release.assets ?? new GithubAsset[0]).Where(a => a != null && a.name == AssetName).Take(2).ToArray();
        if (assets.Length != 1) throw InvalidRelease();
        var asset = assets[0];
        string expectedUrl = Github + "download/" + release.tag_name + "/" + AssetName;
        if (asset.state != "uploaded" || asset.browser_download_url != expectedUrl || asset.size <= 0 ||
            asset.size > MaxInstaller || asset.digest == null ||
            !Regex.IsMatch(asset.digest, @"\Asha256:[a-fA-F0-9]{64}\z", RegexOptions.CultureInvariant)) throw InvalidRelease();
        return new ReleaseUpdate(offered, new Uri(expectedUrl), asset.size, asset.digest.Substring(7));
    }

    private static Version ParseTag(string tag)
    {
        Version offered;
        if (tag == null || !Regex.IsMatch(tag, @"\Av[0-9]+\.[0-9]+\.[0-9]+\z", RegexOptions.CultureInvariant) ||
            !Version.TryParse(tag.Substring(1), out offered)) throw InvalidRelease();
        return new Version(offered.Major, offered.Minor, offered.Build, 0);
    }

    internal static void CleanupOldDownloads(string directory = null)
    {
        string root = directory ?? UpdatesDirectory;
        if (!Directory.Exists(root)) return;
        try
        {
            foreach (string folder in Directory.GetDirectories(root))
            {
                try { Directory.Delete(folder, true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal async Task<string> Download(string proxy, CancellationToken token)
    {
        string folder = Path.Combine(UpdatesDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string file = Path.Combine(folder, AssetName);
        try
        {
            using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                await Transfer(DownloadUri, proxy, output, size ?? MaxInstaller, "application/octet-stream", true,
                    TimeSpan.FromMinutes(5), token).ConfigureAwait(false);
            Verify(file);
            token.ThrowIfCancellationRequested();
            return file;
        }
        catch
        {
            try { File.Delete(file); Directory.Delete(folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    internal void Verify(string file)
    {
        using (var stream = File.OpenRead(file))
            Verify(file, stream);
    }

    private void Verify(string file, Stream stream)
    {
        using (var hash = SHA256.Create())
        {
            if (stream.Length <= 0 || stream.Length > MaxInstaller || size.HasValue && stream.Length != size.Value ||
                !String.Equals(BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", ""), digest, StringComparison.OrdinalIgnoreCase))
                throw new ProxyFailure("Контрольная сумма установщика не совпала. Попробуйте загрузить обновление снова.");
        }
        string fileVersion = FileVersionInfo.GetVersionInfo(file).FileVersion;
        if (fileVersion == null || fileVersion.Trim() != Version.ToString(4))
            throw new ProxyFailure("Версия установщика не соответствует выбранному релизу SG VPN.");
    }

    internal void Launch(string file)
    {
        using (var stream = File.OpenRead(file))
        {
            Verify(file, stream);
            using (Process.Start(new ProcessStartInfo(file)
            { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(file) })) { }
        }
    }

    private static HttpWebRequest CreateRequest(Uri location, string proxy, string accept)
    {
        var request = (HttpWebRequest)WebRequest.Create(location);
        request.UserAgent = "SG-VPN/" + InstalledVersion.ToString(3);
        request.Accept = accept;
        request.AllowAutoRedirect = false;
        request.Proxy = proxy == null ? null : new WebProxy(proxy);
        return request;
    }

    private static bool IsRedirect(HttpStatusCode status)
    {
        return status == HttpStatusCode.MovedPermanently || status == HttpStatusCode.Found ||
            status == HttpStatusCode.SeeOther || status == HttpStatusCode.TemporaryRedirect || (int)status == 308;
    }

    private static async Task Transfer(Uri location, string proxy, Stream output, long limit, string accept,
        bool allowDownloadRedirect, TimeSpan duration, CancellationToken token)
    {
        using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            deadline.CancelAfter(duration);
            for (int redirects = 0; redirects <= 4; redirects++)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var request = CreateRequest(location, proxy, accept);
                using (deadline.Token.Register(request.Abort))
                using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                {
                    if (IsRedirect(response.StatusCode))
                    {
                        Uri next;
                        if (!allowDownloadRedirect || !Uri.TryCreate(location, response.Headers[HttpResponseHeader.Location], out next) ||
                            !IsDownloadRedirect(next)) throw InvalidRelease();
                        location = next;
                        continue;
                    }
                    if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > limit) throw InvalidRelease();
                    using (var input = response.GetResponseStream())
                    {
                        var buffer = new byte[65536];
                        long total = 0;
                        int count;
                        while ((count = await input.ReadAsync(buffer, 0, buffer.Length, deadline.Token).ConfigureAwait(false)) > 0)
                        {
                            total += count;
                            if (total > limit) throw InvalidRelease();
                            await output.WriteAsync(buffer, 0, count, deadline.Token).ConfigureAwait(false);
                        }
                    }
                    return;
                }
            }
        }
        throw InvalidRelease();
    }

    internal static bool IsDownloadRedirect(Uri uri)
    {
        return uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
            (uri.Host == "release-assets.githubusercontent.com" || uri.Host == "objects.githubusercontent.com" ||
             uri.Host == "github.com" && uri.AbsolutePath.StartsWith("/" + Repo + "/releases/download/", StringComparison.Ordinal));
    }

    private static ProxyFailure InvalidRelease()
    {
        return new ProxyFailure("GitHub вернул неподходящие данные обновления SG VPN.");
    }

    private sealed class GithubRelease
    {
        public GithubRelease() { }
        public string tag_name { get; set; }
        public bool draft { get; set; }
        public bool prerelease { get; set; }
        public GithubAsset[] assets { get; set; }
    }

    private sealed class GithubAsset
    {
        public GithubAsset() { }
        public string name { get; set; }
        public string state { get; set; }
        public string browser_download_url { get; set; }
        public long size { get; set; }
        public string digest { get; set; }
    }
}
