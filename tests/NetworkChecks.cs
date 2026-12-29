using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Web.Script.Serialization;

internal static class NetworkChecks
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Credentials.Profile = ProxyProfile.Parse("203.0.113.10", "3128", "1080");
            if (args.Length == 1 && args[0] == "--hold") { Thread.Sleep(60000); return 0; }
            if (args.Length == 1 && args[0] == "--assistant-window")
            {
                using (var form = new AssistantTestWindow { StartPosition = FormStartPosition.Manual,
                    Location = new System.Drawing.Point(-30000, -30000) })
                    Application.Run(form);
                return 0;
            }
            if (args.Length == 2 && args[0] == "--crash-host") { RunCrashHost(args[1]); return 0; }
            if (args.Length == 1 && args[0] == "--provider-rejection") { CheckProviderRejection(); return 0; }
            if (args.Length == 1 && args[0] == "--saved-account") { CheckSavedAccount(); return 0; }
            if (args.Length == 1 && args[0] == "--system-profile") { CheckSystemProfile(); return 0; }
            if (args.Length == 1 && args[0] == "--apps") { CheckAppExclusions(); return 0; }
            if (args.Length == 1 && args[0] == "--embedded-amnezia") { CheckEmbeddedAmnezia(); return 0; }
            if (args.Length == 1 && args[0] == "--embedded-vless") { CheckEmbeddedAmnezia(true); return 0; }
            if (args.Length == 1 && args[0] == "--ipv4-only") { CheckIpv4Only(); return 0; }
            if (args.Length == 1 && args[0] == "--ipv6-routing") { CheckIpv6ExitConfiguration(); CheckIpv6ExitRouting(); return 0; }
            if (args.Length == 1 && args[0] == "--transport-profiles") { CheckTransportProfiles(); return 0; }
            if (args.Length == 2 && args[0] == "--validate-awg-config")
            {
                EmbeddedAmnezia.Parse(File.ReadAllText(args[1]));
                Console.WriteLine("PASS AmneziaWG export parsed");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--chain-diagnostics") { CheckStartupChainDiagnostics(); return 0; }
            if (args.Length == 1 && args[0] == "--update") { CheckReleaseUpdate(); return 0; }
            if (args.Length == 1 && args[0] == "--session-time-zone") { CheckSessionTimeZone(); return 0; }
            if (args.Length == 2 && args[0] == "--check-current-update")
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                var installed = Version.Parse(args[1] + ".0");
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
                    Assert(ReleaseUpdate.Check(null, timeout.Token, installed).GetAwaiter().GetResult() == null,
                        "The updater offered a release when the latest public version was already installed.");
                Console.WriteLine("PASS latest public version is already installed");
                return 0;
            }
            if (args.Length == 2 && args[0] == "--published-update")
            {
                ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(100)))
                {
                    var release = ReleaseUpdate.Check(null, timeout.Token, new Version(1, 2, 0, 0)).GetAwaiter().GetResult();
                    Assert(release != null && release.Version.ToString(3) == args[1], "The published update did not match.");
                    Console.WriteLine("PASS latest public GitHub release " + release.Version.ToString(3));
                    string path = release.Download(null, timeout.Token).GetAwaiter().GetResult();
                    File.Delete(path);
                    Directory.Delete(Path.GetDirectoryName(path));
                    Console.WriteLine("PASS public GitHub update metadata, installer download, SHA-256 and file version");
                }
                return 0;
            }
            if (args.Length == 1 && args[0] == "--antigravity-diagnostics")
            {
                var probes = AntigravityDiagnostics.Hosts.Select(host =>
                    AntigravityDiagnostics.Probe(host, null, CancellationToken.None));
                var results = Task.WhenAll(probes).GetAwaiter().GetResult();
                foreach (var row in results) Console.WriteLine(row.Host + " | " + row.Dns + " | " + row.Https);
                Assert(results.All(result => result.Dns == "Адрес получен" && result.Https.StartsWith("HTTP ")),
                    "One or more Google endpoints failed DNS or HTTPS diagnostics.");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--amnezia-import")
            {
                var saved = AmneziaSiteImport.Read();
                var entries = SiteExclusions.Parse(String.Join(Environment.NewLine, saved));
                Assert(entries.Length > 0, "No exclusions were found in the installed Amnezia client.");
                Console.WriteLine("PASS installed Amnezia exclusion list: " + saved.Length + " read, " + entries.Length + " importable, " +
                    entries.Count(SiteExclusions.IsAddressRange) + " IP addresses or ranges");
                return 0;
            }
            if (args.Length == 1 && args[0] == "--ui") { CheckUi(); CheckTrayLifecycle(); CheckAssistantShutdown(); return 0; }
            CheckIpv6ExitConfiguration();
            CheckSessionTimeZone();
            CheckAmneziaStartup();
            CheckConnectionLogAndOutage();
            CheckStartupChainDiagnostics();
            CheckReleaseUpdate();
            CheckVault();
            CheckRelay();
            CheckConcurrentRelayShutdown();
            CheckAmneziaImport();
            CheckSiteExclusions();
            CheckFailure();
            CheckCrash();
            CheckUi();
            CheckTrayLifecycle();
            CheckAssistantShutdown();
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
            return 1;
        }
    }

    private static void CheckSessionTimeZone()
    {
        string directory = Path.Combine(Path.GetTempPath(), "sg-vpn-zone-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string zone = "Russian Standard Time";
            bool fail = false;
            Func<string> read = () => zone;
            Action<string> write = value =>
            {
                if (fail) throw new IOException("Simulated failure");
                zone = value;
            };
            var session = new SessionTimeZone(directory, read, write);
            Assert(!session.Enabled, "Time zone switching must be disabled by default.");
            session.Enabled = true;
            Assert(new SessionTimeZone(directory, read, write).Enabled, "Setting was not persisted.");
            session.Begin();
            Assert(zone == "Singapore Standard Time", "Singapore zone was not applied.");
            var oldSession = new SessionTimeZone(directory, read, write);
            oldSession.End();
            Assert(zone == "Singapore Standard Time", "An inactive session restored another session's zone.");
            bool competitorRejected = false;
            var competitor = new Thread(() =>
            {
                try { new SessionTimeZone(directory, read, write).Begin(); }
                catch (IOException) { competitorRejected = true; }
            });
            competitor.Start();
            competitor.Join();
            Assert(competitorRejected && zone == "Singapore Standard Time", "Concurrent session was not rejected.");
            session.End();
            Assert(zone == "Russian Standard Time" && !session.NeedsRecovery(), "Original zone was not restored.");

            Exception threadError = null;
            var crashed = new Thread(() =>
            {
                try { new SessionTimeZone(directory, read, write).Begin(); }
                catch (Exception error) { threadError = error; }
            });
            crashed.Start();
            crashed.Join();
            Assert(threadError == null, "The interrupted session did not start.");
            var restarted = new SessionTimeZone(directory, read, write);
            Assert(restarted.NeedsRecovery(), "Interrupted session was not detected.");
            fail = true;
            bool restoreFailed = false;
            try { restarted.Recover(); }
            catch (IOException) { restoreFailed = true; }
            fail = false;
            Assert(restoreFailed && restarted.NeedsRecovery(), "Failed restoration did not retain recovery state.");
            restarted.Recover();
            session.End();
            Assert(zone == "Russian Standard Time" && !restarted.NeedsRecovery(), "Recovery failed.");

            session.Begin();
            zone = "Tokyo Standard Time";
            session.End();
            Assert(zone == "Tokyo Standard Time", "Manual time zone change was overwritten.");

            zone = "Russian Standard Time";
            crashed = new Thread(() =>
            {
                try { new SessionTimeZone(directory, read, write).Begin(); }
                catch (Exception error) { threadError = error; }
            });
            crashed.Start();
            crashed.Join();
            Assert(threadError == null, "The second interrupted session did not start.");
            restarted = new SessionTimeZone(directory, read, write);
            restarted.KeepCurrent();
            session.End();
            Assert(zone == "Singapore Standard Time" && !restarted.NeedsRecovery(), "Keeping current zone failed.");

            session.Begin();
            session.End();
            Assert(zone == "Singapore Standard Time" && !session.NeedsRecovery(), "An existing Singapore zone was changed.");

            zone = "Russian Standard Time";
            fail = true;
            bool failed = false;
            try { session.Begin(); }
            catch (IOException) { failed = true; }
            Assert(failed && zone == "Russian Standard Time", "A failed zone change was not reported.");
            fail = false;
            if (session.NeedsRecovery()) session.Recover();
            session.Enabled = false;
            Assert(!new SessionTimeZone(directory, read, write).Enabled, "Disabled setting was not persisted.");
            Console.WriteLine("PASS session time zone switching and recovery");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void CheckReleaseUpdate()
    {
        string binary = typeof(NetworkChecks).Assembly.Location;
        string digest;
        using (var stream = File.OpenRead(binary))
        using (var hash = SHA256.Create()) digest = "sha256:" + BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
        var version = ReleaseUpdate.InstalledVersion;
        string tag = "v" + version.ToString(3);
        string url = "https://github.com/OlgaKaturkina/sg-vpn/releases/download/" + tag + "/" + ReleaseUpdate.AssetName;
        string json = new JavaScriptSerializer().Serialize(new
        {
            tag_name = tag,
            draft = false,
            prerelease = false,
            assets = new[] {
                new { name = ReleaseUpdate.AssetName, state = "uploaded", browser_download_url = url,
                    size = new FileInfo(binary).Length, digest }
            }
        });
        var older = version.Build > 0 ? new Version(version.Major, version.Minor, version.Build - 1, 0) :
            version.Minor > 0 ? new Version(version.Major, version.Minor - 1, 0, 0) :
            new Version(version.Major - 1, 0, 0, 0);
        var release = ReleaseUpdate.Parse(json, older);
        Assert(release != null && release.Version == version && release.DownloadUri.AbsoluteUri == url, "Update discovery failed.");
        Assert(ReleaseUpdate.Parse(json, version) == null &&
            ReleaseUpdate.Parse(json, new Version(version.Major, version.Minor, version.Build + 1, 0)) == null &&
            ReleaseUpdate.Parse(json.Replace("\"prerelease\":false", "\"prerelease\":true"), older) == null &&
            ReleaseUpdate.Parse(json.Replace("\"draft\":false", "\"draft\":true"), older) == null,
            "An equal, older, draft or prerelease version was offered.");
        foreach (string invalid in new[] { json.Replace(digest, "sha256:broken"),
            json.Replace("https://github.com/", "https://example.test/"), json.Replace("uploaded", "new"),
            json.Replace(ReleaseUpdate.AssetName, "other.exe") })
        {
            bool rejected = false;
            try { ReleaseUpdate.Parse(invalid, older); }
            catch (ProxyFailure) { rejected = true; }
            Assert(rejected, "Invalid update metadata was accepted.");
        }
        Assert(ReleaseUpdate.IsDownloadRedirect(new Uri("https://release-assets.githubusercontent.com/fixture")) &&
            !ReleaseUpdate.IsDownloadRedirect(new Uri("http://release-assets.githubusercontent.com/fixture")) &&
            !ReleaseUpdate.IsDownloadRedirect(new Uri("https://release-assets.githubusercontent.com.example.test/fixture")),
            "An update redirect crossed the release download boundary.");
        string tagPage = "https://github.com/OlgaKaturkina/sg-vpn/releases/tag/" + tag;
        Assert(ReleaseUpdate.GetPublicTag(new Uri(tagPage)) == tag, "GitHub latest redirect was not recognized.");
        foreach (string invalid in new[] { tagPage.Replace("github.com", "example.test"), tagPage + "/extra",
            tagPage + "?value=unexpected" })
        {
            bool rejected = false;
            try { ReleaseUpdate.GetPublicTag(new Uri(invalid)); }
            catch (ProxyFailure) { rejected = true; }
            Assert(rejected, "An unrelated or unexpected GitHub latest redirect was accepted.");
        }
        string assetRow = "<li><a href=\"" + new Uri(url).AbsolutePath + "\">" + ReleaseUpdate.AssetName +
            "</a>\n<clipboard-copy value=\"" + digest + "\"></clipboard-copy></li>";
        string otherRow = assetRow.Replace(ReleaseUpdate.AssetName, "another.exe")
            .Replace(digest, "sha256:" + new string('0', 64));
        var publicRelease = ReleaseUpdate.ParsePublicAsset(otherRow + assetRow, tag);
        Assert(publicRelease.Version == version && publicRelease.DownloadUri == release.DownloadUri,
            "The fallback did not find the expected installer in the public release page.");
        foreach (string invalid in new[] { otherRow, assetRow + assetRow, otherRow + assetRow.Replace(digest, "sha256:broken") })
        {
            bool rejected = false;
            try { ReleaseUpdate.ParsePublicAsset(invalid, tag); }
            catch (ProxyFailure) { rejected = true; }
            Assert(rejected, "Invalid installer metadata from the public release page was accepted.");
        }
        release.Verify(binary);
        publicRelease.Verify(binary);
        string candidate = Path.GetTempFileName();
        try
        {
            byte[] modified = File.ReadAllBytes(binary);
            modified[modified.Length - 1] ^= 1;
            File.WriteAllBytes(candidate, modified);
            foreach (var source in new[] { release, publicRelease })
            {
                bool rejected = false;
                try { source.Verify(candidate); }
                catch (ProxyFailure) { rejected = true; }
                Assert(rejected, "An altered update installer was accepted.");
            }
        }
        finally { File.Delete(candidate); }
        string staleRoot = Path.Combine(Path.GetTempPath(), "SGVpnUpdates-" + Guid.NewGuid().ToString("N"));
        string staleSubdir = Path.Combine(staleRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staleSubdir);
        File.WriteAllText(Path.Combine(staleSubdir, ReleaseUpdate.AssetName), "stale");
        try
        {
            ReleaseUpdate.CleanupOldDownloads(staleRoot);
            Assert(Directory.GetDirectories(staleRoot).Length == 0, "Old update folders were not cleaned up.");
        }
        finally
        {
            if (Directory.Exists(staleRoot)) Directory.Delete(staleRoot, true);
        }
        Console.WriteLine("PASS update version comparison, GitHub Releases fallback, trusted URLs and rejection of a tampered installer");
    }

    private static void CheckAmneziaImport()
    {
        byte[] registryValue;
        using (var stream = new MemoryStream())
        {
            WriteQtNumber(stream, 8);
            WriteQtNumber(stream, 3);
            WriteQtText(stream, "sample.test");
            WriteQtNumber(stream, 11);
            WriteQtNumber(stream, 1);
            WriteQtText(stream, "192.0.2.10");
            WriteQtText(stream, "198.51.100.9");
            WriteQtNumber(stream, 10);
            WriteQtText(stream, "");
            WriteQtText(stream, ".ru");
            WriteQtNumber(stream, 11);
            WriteQtNumber(stream, 0);
            registryValue = Encoding.Unicode.GetBytes("@Variant(" +
                Encoding.GetEncoding(28591).GetString(stream.ToArray()) + ")\0");
        }
        var imported = AmneziaSiteImport.Decode(registryValue);
        Assert(imported.SequenceEqual(new[] { "sample.test", "198.51.100.9", ".ru" }),
            "Amnezia import lost entries or included cached addresses.");
        Assert(SiteExclusions.Parse(String.Join("\n", imported)).SequenceEqual(new[] { "sample.test", "198.51.100.9/32" }),
            "The built-in .ru rule was duplicated or an imported entry was lost.");
        Assert(AmneziaSiteImport.Decode(null).Length == 0, "Missing Amnezia settings did not yield an empty list.");
        bool rejected = false;
        try { AmneziaSiteImport.Decode(registryValue.Take(registryValue.Length - 6).ToArray()); }
        catch (ProxyFailure) { rejected = true; }
        Assert(rejected, "A truncated Amnezia list was accepted.");
        Console.WriteLine("PASS Qt Amnezia import, explicit IP address and exclusion of cached addresses");
    }

    private static void WriteQtNumber(Stream stream, int number)
    {
        for (int shift = 24; shift >= 0; shift -= 8) stream.WriteByte((byte)(number >> shift));
    }

    private static void WriteQtText(Stream stream, string text)
    {
        byte[] bytes = Encoding.BigEndianUnicode.GetBytes(text);
        WriteQtNumber(stream, bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void CheckConnectionLogAndOutage()
    {
        string folder = Path.Combine(Path.GetTempPath(), "SGVpnChecks-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(folder, "connection.log");
        var log = new ConnectionLog("Системное подключение", path);
        try
        {
            log.Step("Проверка маршрута");
            log.Fail("Прокси недоступен.", new WebException("secret-test-value",
                new SocketException((int)SocketError.ConnectionRefused), WebExceptionStatus.ConnectFailure, null));
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            using (var window = new SgWindow())
            using (var tunnel = new SystemTunnel())
            {
                var type = typeof(SgWindow);
                var tunnelField = type.GetField("tunnel", instance);
                tunnelField.SetValue(window, tunnel);
                type.GetField("activeLog", instance).SetValue(window, log);
                log.Step("Сеанс");
                var outage = type.GetMethod("ShowOutage", instance);
                outage.Invoke(window, new object[] { "Локальный API Amnezia не ответил." });
                outage.Invoke(window, new object[] { "Повторный сигнал." });
                Assert(ReferenceEquals(tunnelField.GetValue(window), tunnel), "Outage detached the system tunnel.");
                var notice = (Label)type.GetField("notice", instance).GetValue(window);
                Assert(notice.Text == "Kill Switch включён.", "Outage did not display that the kill switch stayed enabled.");
                type.GetMethod("ReleaseNetworkLock", instance).Invoke(window, new object[] { window, EventArgs.Empty });
                Assert(tunnelField.GetValue(window) == null, "Explicit unblock did not detach the system tunnel.");
            }
            string[] lines = File.ReadAllLines(path);
            Assert(lines.Any(line => line.Contains("Проверка маршрута") && line.Contains("ConnectionRefused") &&
                line.Contains("ConnectFailure")), "Connection log lost the failed stage or network error codes.");
            Assert(!lines.Any(line => line.Contains("secret-test-value")), "Connection log exposed a raw exception message.");
            Assert(lines.Count(line => line.Contains("Обрыв связи") && line.Contains("Kill Switch остаётся включён")) == 1 &&
                !lines.Any(line => line.Contains("Повторный сигнал")), "Outage was not recorded once with the retained kill switch.");
            Assert(lines.Any(line => line.Contains("Kill Switch SG VPN снят")), "Explicit unblock was not recorded.");
            File.WriteAllBytes(path, new byte[1024 * 1024]);
            log.Record("Проверка ротации.");
            Assert(new FileInfo(path + ".1").Length == 1024 * 1024 &&
                File.ReadAllText(path).Contains("Проверка ротации."), "Connection log did not rotate.");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".1");
            if (Directory.Exists(folder)) Directory.Delete(folder);
        }
        Console.WriteLine("PASS connection log, safe diagnostics, rotation and keeping the system session on outage");
    }

    private static string FixtureAwg()
    {
        string key = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
        return "[Interface]\nPrivateKey = " + key + "\nAddress = 192.0.2.2/32\nHeaderProtectionKey = " + key +
            "\nRekeyTimeout = 3-8\nRandomTrailers = true\n[Peer]\nPublicKey = " + key +
            "\nEndpoint = 198.51.100.22:3443\nAllowedIPs = 0.0.0.0/0, ::/0\nPersistentKeepalive = 25\n";
    }

    private static string FixtureVless(string transport = "tcp")
    {
        string key = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()).TrimEnd('=');
        return "vless://13a59535-5e8f-4d61-b99b-d04dcb9ab014@198.51.100.22:3443?security=reality&type=" +
            transport + "&sni=www.example.test&fp=chrome&pbk=" + key + "&sid=0123";
    }

    private static void CheckTransportProfiles()
    {
        string home = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "catalog-fixture-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new TransportProfileStore(home);
            var catalog = store.Read();
            Assert(catalog.Selected() == null && catalog.Ipv6ProfileId == null, "An empty profile catalog selected a carrier or IPv6 exit.");
            var germanAwg = catalog.Add("Германия", TransportProfile.Awg, FixtureAwg());
            var germanVless = catalog.Add("германия", TransportProfile.Vless, FixtureVless());
            var another = catalog.Add("Гренландия", TransportProfile.Awg, FixtureAwg());
            string first = germanAwg.Id;
            Assert(catalog.Add("Германия", TransportProfile.Awg, FixtureAwg()).Id == first &&
                catalog.Profiles.Count == 3, "Replacing one profile changed another country or protocol.");
            Assert(germanVless.Country == germanAwg.Country && !germanVless.GetConnection().UsesUdp &&
                another.GetConnection().UsesUdp, "Catalog did not retain UDP/TCP carrier selection.");
            Assert(EmbeddedAmnezia.ParseVless(FixtureVless("xhttp") + "&path=%2Ffixture&mode=packet-up").Outbound.ContainsKey("xhttp-opts"),
                "VLESS XHTTP was not parsed.");
            foreach (string invalid in new[] { "vpn://fixture", FixtureVless().Replace("security=reality", "security=none"),
                FixtureVless() + "&pbk=conflicting", FixtureVless("ws") })
            {
                bool denied = false;
                try { catalog.Add("Новый профиль", TransportProfile.Vless, invalid); }
                catch (ProxyFailure) { denied = true; }
                Assert(denied, "Accepted an unsupported or ambiguous profile.");
            }
            catalog.SelectedId = germanVless.Id;
            catalog.Ipv6ProfileId = another.Id;
            store.Save(catalog);
            var saved = store.Read();
            Assert(saved.Selected().Id == germanVless.Id && saved.Profiles.Count == 3 && saved.Ipv6ProfileId == another.Id, "Selection or profiles were lost after save.");
            Assert(!Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(home, "TransportProfiles.dpapi"))).Contains("vless://"),
                "A plaintext profile was written to disk.");
            Console.WriteLine("PASS DPAPI profile catalog, country/protocol selection, replacement and invalid profile rejection");
        }
        finally { if (Directory.Exists(home)) Directory.Delete(home, true); }
    }

    private static void CheckIpv6ExitConfiguration()
    {
        var profile = EmbeddedAmnezia.Parse(FixtureAwg());
        var separate = EmbeddedAmnezia.ParseVless(FixtureVless().Replace("198.51.100.22", "198.51.100.23"));
        var local = new NetworkCredential("fixture-local", "fixture-local-password");
        var upstream = new NetworkCredential("fixture-provider", "fixture-provider-password");
        var serializer = new JavaScriptSerializer();
        string baseline = profile.MakeConfig(profile.ResolvePeer(), "Ethernet", 19001, local, upstream);
        var original = serializer.Deserialize<Dictionary<string, object>>(baseline);
        Assert(((System.Collections.IList)original["rules"]).Cast<string>().SequenceEqual(new[] { "MATCH,SG-IPRoyal" }),
            "An unconfigured IPv6 exit changed the existing route.");
        string configured = profile.MakeConfig(profile.ResolvePeer(), "Ethernet", 19001, local, upstream,
            separate, separate.ResolvePeer());
        var split = serializer.Deserialize<Dictionary<string, object>>(configured);
        var proxies = (System.Collections.IList)split["proxies"];
        var originalProxies = (System.Collections.IList)original["proxies"];
        Assert(serializer.Serialize(proxies[0]) == serializer.Serialize(originalProxies[0]) &&
            serializer.Serialize(proxies[1]) == serializer.Serialize(originalProxies[1]),
            "Adding an IPv6 exit changed the IPRoyal IPv4 chain.");
        Assert(((System.Collections.IList)split["rules"]).Cast<string>().SequenceEqual(new[] {
            "IP-CIDR6,::/0,SG-IPv6,no-resolve", "MATCH,SG-IPRoyal" }),
            "The IPv6 exit is missing or can be shadowed by the default IPRoyal route.");
        var ipv6 = (Dictionary<string, object>)proxies[2];
        Assert((string)ipv6["name"] == "SG-IPv6" && (string)ipv6["server"] == "198.51.100.23",
            "The IPv6 exit did not use its selected endpoint.");
        Assert((string)separate.Outbound["name"] == "SG-Amnezia",
            "Generating the IPv6 exit mutated its reusable transport profile.");
        var shared = serializer.Deserialize<Dictionary<string, object>>(profile.MakeConfig(profile.ResolvePeer(),
            "Ethernet", 19001, local, upstream, profile, profile.ResolvePeer()));
        Assert(((System.Collections.IList)shared["proxies"]).Count == 2 &&
            ((System.Collections.IList)shared["rules"]).Cast<string>().SequenceEqual(new[] {
                "IP-CIDR6,::/0,SG-Amnezia,no-resolve", "MATCH,SG-IPRoyal" }),
            "Sharing the transport duplicated the peer or routed IPv6 back to IPRoyal.");
        Console.WriteLine("PASS IPv6 exit selection preserves IPv4, prioritizes IPv6, shares peers and leaves profiles reusable");
    }

    private static void CheckIpv6ExitRouting()
    {
        var v4 = Listen();
        var v6 = Listen();
        var profile = EmbeddedAmnezia.Parse(FixtureAwg());
        var separate = EmbeddedAmnezia.ParseVless(FixtureVless());
        var local = new NetworkCredential("fixture-local", "fixture-password");
        int port = SystemTunnel.FreePort(0);
        int control;
        do { control = SystemTunnel.FreePort(0); } while (control == port);
        var serializer = new JavaScriptSerializer();
        var config = serializer.Deserialize<Dictionary<string, object>>(profile.MakeConfig(profile.ResolvePeer(), null,
            port, local, new NetworkCredential("fixture-provider", "fixture-password"), separate, separate.ResolvePeer()));
        // Replace external transports with controlled local endpoints while preserving the generated route rules.
        config["proxies"] = new object[] {
            new { name = "SG-IPRoyal", type = "socks5", server = "127.0.0.1", port = Endpoint(v4).Port },
            new { name = "SG-IPv6", type = "socks5", server = "127.0.0.1", port = Endpoint(v6).Port }
        };
        string home = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ipv6-fixture-" + Guid.NewGuid().ToString("N"));
        string key = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        try
        {
            using (var job = new BrowserSession())
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25)))
            using (var process = EmbeddedAmnezia.StartBootstrap(job, control, key, home))
            {
                try
                {
                    WaitForLoopback(control, process, "IPv6 fixture control");
                    EmbeddedAmnezia.ApplyConfig(control, key, serializer.Serialize(config), timeout.Token);
                    WaitForLoopback(port, process, "IPv6 fixture SOCKS");
                    CheckMockIpv6Route(v4, port, local, IPAddress.Parse("192.0.2.17"));
                    CheckMockIpv6Route(v6, port, local, IPAddress.Parse("2001:db8::17"));
                    Assert(!v4.Pending() && !v6.Pending(), "The core opened an unexpected outbound path.");
                }
                finally
                {
                    if (!process.HasExited) process.Kill();
                    process.WaitForExit();
                }
            }
            Console.WriteLine("PASS real Mihomo routes IPv4 and IPv6 to distinct loopback SOCKS exits");
        }
        finally
        {
            v4.Stop();
            v6.Stop();
            if (Directory.Exists(home)) Directory.Delete(home, true);
        }
    }

    private static void CheckMockIpv6Route(TcpListener expected, int port, NetworkCredential local, IPAddress destination)
    {
        Task upstream = Task.Run(() =>
        {
            using (var client = Accept(expected))
            {
                var stream = client.GetStream();
                Assert(stream.ReadByte() == 5, "The outbound did not use SOCKS5.");
                int methods = stream.ReadByte();
                ReadExact(stream, methods);
                stream.Write(new byte[] { 5, 0 }, 0, 2);
                string header = ReadExact(stream, 4);
                int family = destination.AddressFamily == AddressFamily.InterNetworkV6 ? 4 : 1;
                Assert(header[0] == 5 && header[1] == 1 && header[3] == family,
                    "The outbound address family changed.");
                string address = ReadExact(stream, destination.GetAddressBytes().Length);
                Assert(address.Select(value => (byte)value).SequenceEqual(destination.GetAddressBytes()),
                    "The outbound destination changed.");
                ReadExact(stream, 2);
                stream.Write(new byte[] { 5, 0, 0, 1, 127, 0, 0, 1, 0, 80 }, 0, 10);
                Assert(ReadExact(stream, 4) == "ping", "The outbound payload was lost.");
                Write(stream, "pong");
            }
        });
        using (var client = Local(port))
        {
            var stream = client.GetStream();
            stream.Write(new byte[] { 5, 1, 2 }, 0, 3);
            Assert(ReadExact(stream, 2) == "\u0005\u0002", "The local SOCKS listener skipped authentication.");
            byte[] user = Encoding.UTF8.GetBytes(local.UserName), password = Encoding.UTF8.GetBytes(local.Password);
            var auth = new List<byte> { 1, (byte)user.Length };
            auth.AddRange(user);
            auth.Add((byte)password.Length);
            auth.AddRange(password);
            byte[] packet = auth.ToArray();
            stream.Write(packet, 0, packet.Length);
            Assert(ReadExact(stream, 2) == "\u0001\u0000", "Fixture authentication failed.");
            var command = new List<byte> { 5, 1, 0,
                (byte)(destination.AddressFamily == AddressFamily.InterNetworkV6 ? 4 : 1) };
            command.AddRange(destination.GetAddressBytes());
            command.AddRange(new byte[] { 0, 80 });
            packet = command.ToArray();
            stream.Write(packet, 0, packet.Length);
            string reply = ReadExact(stream, 4);
            Assert(reply[0] == 5 && reply[1] == 0, "The core rejected the fixture destination.");
            int length = reply[3] == 1 ? 4 : reply[3] == 4 ? 16 : stream.ReadByte();
            ReadExact(stream, length + 2);
            Write(stream, "ping");
            Assert(ReadExact(stream, 4) == "pong", "The response did not return through the selected exit.");
        }
        Assert(upstream.Wait(6000), "The selected mock SOCKS exit did not finish.");
    }

    private static void CheckEmbeddedAmnezia(bool vless = false)
    {
        string input = FixtureAwg();
        var profile = vless ? EmbeddedAmnezia.ParseVless(FixtureVless()) : EmbeddedAmnezia.Parse(input);
        Assert(profile.UsesUdp != vless, "Wrong network protocol for the carrier filter.");
        Assert(profile.Port == 3443 && profile.ResolvePeer().Equals(IPAddress.Parse("198.51.100.22")), "Wrong carrier endpoint.");
        bool invalid = false;
        try { EmbeddedAmnezia.Parse(input.Replace("HeaderProtectionKey", "UnknownKey")); }
        catch (ProxyFailure) { invalid = true; }
        Assert(invalid, "A profile without a header protection key was accepted.");
        var routed = TunRoutes.SessionPrefixes(new[] { profile.ResolvePeer() }).ToArray();
        Assert(!routed.Any(prefix => prefix.Contains(TunRoutes.Prefix.Parse("10.44.1.7/32")) ||
            prefix.Contains(TunRoutes.Prefix.Parse("198.51.100.22/32"))), "Private RDP or the carrier entered the TUN routes.");

        var upstream = new NetworkCredential("fixture-user", "fixture-password");
        var local = new NetworkCredential("sg", Guid.NewGuid().ToString("N"));
        int port = SystemTunnel.FreePort(0);
        var serializer = new JavaScriptSerializer();
        string config = profile.MakeConfig(profile.ResolvePeer(), null, port, local, upstream);
        var proxy = serializer.Deserialize<Dictionary<string, object>>(config);
        var entries = (System.Collections.IList)proxy["proxies"];
        var socks = (Dictionary<string, object>)entries[1];
        Assert((string)socks["dialer-proxy"] == "SG-Amnezia" && (string)socks["server"] == Credentials.Profile.Address,
            "The local core is not routing IPRoyal over AmneziaWG.");
        string bridge = SystemTunnel.Config(upstream, port, 0, null, new[] { "example.ru" }, "Ethernet", null, local);
        Assert(bridge.Contains("sg-direct") && bridge.Contains("example.ru") && !bridge.Contains(upstream.Password),
            "The TUN configuration lost its direct sites or repeated the upstream password.");
        Console.WriteLine("PASS " + (vless ? "VLESS Reality" : "AmneziaWG") + " profile, IPRoyal chain, direct sites, RDP and carrier routes");

        int control;
        do { control = SystemTunnel.FreePort(0); } while (control == port);
        string keyForControl = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        string home = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "embedded-fixture-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(home);
            string tunConfig = Path.Combine(home, "tun-fixture.json");
            File.WriteAllText(tunConfig, SystemTunnel.Config(upstream, port, 0, "SG VPN TUN fixture",
                new[] { "example.ru" }, "Ethernet", null, local), new UTF8Encoding(false));
            var check = new ProcessStartInfo(SystemTunnel.EnginePath, "check -c \"" + tunConfig + "\"") {
                UseShellExecute = false, CreateNoWindow = true
            };
            using (var validator = Process.Start(check))
            {
                try { Assert(validator.WaitForExit(9000) && validator.ExitCode == 0, "sing-box rejected the embedded carrier TUN configuration."); }
                finally { if (!validator.HasExited) validator.Kill(); }
            }
            Console.WriteLine("PASS sing-box validated the built-in carrier TUN configuration");

            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
            using (var job = new BrowserSession())
            using (var process = EmbeddedAmnezia.StartBootstrap(job, control, keyForControl, home))
            {
                try
                {
                    WaitForLoopback(control, process, "control");
                    bool denied = false;
                    try { EmbeddedAmnezia.ApplyConfig(control, "wrong-control-key", config, timeout.Token); }
                    catch (ProxyFailure error)
                    {
                        var network = error.InnerException as WebException;
                        var response = network == null ? null : network.Response as HttpWebResponse;
                        denied = response != null && response.StatusCode == HttpStatusCode.Unauthorized;
                    }
                    Assert(denied, "The loopback controller accepted unauthorized configuration.");
                    EmbeddedAmnezia.ApplyConfig(control, keyForControl, config, timeout.Token);
                    WaitForLoopback(port, process, "SOCKS");
                    CheckLocalSocksLogin(port, new NetworkCredential(local.UserName, "wrong-password"), false);
                    CheckLocalSocksLogin(port, local, true);
                    Console.WriteLine("PASS Mihomo startup, protected config delivery and authenticated loopback SOCKS");
                }
                finally
                {
                    job.Dispose();
                    Assert(process.WaitForExit(3000), "The carrier remained after stopping SG VPN.");
                }
            }
            Console.WriteLine("PASS carrier released its local port");
        }
        finally { if (Directory.Exists(home)) Directory.Delete(home, true); }
    }

    private static void WaitForLoopback(int port, Process process, string endpoint)
    {
        var elapsed = Stopwatch.StartNew();
        SocketError last = SocketError.Success;
        while (elapsed.ElapsedMilliseconds < 10000 && !process.HasExited)
        {
            using (var client = new TcpClient())
            {
                try
                {
                    var pending = client.BeginConnect(IPAddress.Loopback, port, null, null);
                    if (pending.AsyncWaitHandle.WaitOne(300))
                    {
                        client.EndConnect(pending);
                        return;
                    }
                    last = SocketError.TimedOut;
                }
                catch (SocketException error) { last = error.SocketErrorCode; }
            }
            Thread.Sleep(75);
        }
        throw new IOException("The fixture did not open its " + endpoint + " port: " +
            (process.HasExited ? "exit code " + process.ExitCode : last.ToString()) + ".");
    }

    private static void CheckLocalSocksLogin(int port, NetworkCredential login, bool accepted)
    {
        using (var client = new TcpClient())
        {
            client.Connect(IPAddress.Loopback, port);
            client.ReceiveTimeout = client.SendTimeout = 3000;
            var stream = client.GetStream();
            stream.Write(new byte[] { 5, 2, 0, 2 }, 0, 4);
            Assert(stream.ReadByte() == 5 && stream.ReadByte() == 2, "SOCKS accepted unauthenticated local access.");
            byte[] user = Encoding.UTF8.GetBytes(login.UserName);
            byte[] pass = Encoding.UTF8.GetBytes(login.Password);
            byte[] packet = new byte[] { 1, (byte)user.Length }.Concat(user).Concat(new byte[] { (byte)pass.Length }).Concat(pass).ToArray();
            stream.Write(packet, 0, packet.Length);
            Assert(stream.ReadByte() == 1 && (stream.ReadByte() == 0) == accepted, "Unexpected local SOCKS authentication result.");
        }
    }

    private static void CheckStartupChainDiagnostics()
    {
        var credentials = new NetworkCredential("fixture-user", "fixture-password");
        var target = IPAddress.Parse("203.0.113.10");
        const int socksPort = 1080;
        foreach (bool refuseLogin in new[] { true, false })
        {
            var amnezia = Listen();
            var path = Path.GetTempFileName();
            try
            {
                var reply = Task.Run(() =>
                {
                    using (var client = Accept(amnezia))
                    {
                        var stream = client.GetStream();
                        Assert(ReadExact(stream, 3) == "\u0005\u0001\u0000", "Expected Amnezia greeting.");
                        Write(stream, "\u0005\u0000");
                        Assert(ReadExact(stream, 10).Substring(0, 4) == "\u0005\u0001\u0000\u0001", "Expected Amnezia CONNECT.");
                        Write(stream, "\u0005\u0000\u0000\u0001\u0000\u0000\u0000\u0000\u0000\u0000");
                        Assert(ReadExact(stream, 3) == "\u0005\u0001\u0002", "Expected IPRoyal authentication method.");
                        Write(stream, "\u0005\u0002");
                        string auth = ReadExact(stream, 3 + credentials.UserName.Length + credentials.Password.Length);
                        Assert(auth.Contains(credentials.UserName) && auth.EndsWith(credentials.Password),
                            "Expected fixture credentials in the SOCKS5 request.");
                        Write(stream, refuseLogin ? "\u0001\u0001" : "\u0001\u0000");
                        if (!refuseLogin)
                        {
                            ReadExact(stream, 10);
                            Write(stream, "\u0005\u0000\u0000\u0001\u0000\u0000\u0000\u0000\u0000\u0000");
                            Assert(stream.ReadByte() == 0x16, "Expected a TLS handshake before disconnecting.");
                        }
                    }
                });
                var log = new ConnectionLog("Тест", path);
                SystemTunnel.DiagnoseStartupChain(Endpoint(amnezia).Port, target, socksPort, credentials, log, CancellationToken.None);
                Assert(reply.Wait(5000), "The SOCKS diagnostic fixture did not finish.");
                string contents = File.ReadAllText(path, Encoding.UTF8);
                string expected = refuseLogin ? "Диагностика — Авторизация SOCKS5 IPRoyal" : "Диагностика — TLS до Cloudflare";
                Assert(contents.Contains(expected) && (refuseLogin ? contents.Contains("0x01") :
                    contents.Contains("SOCKS5 CONNECT от IPRoyal до Cloudflare: туннель открыт.")),
                    "The log did not isolate the failing link of the startup chain.");
                Assert(!contents.Contains(credentials.UserName) && !contents.Contains(credentials.Password),
                    "SOCKS5 credentials must stay out of the connection log.");
            }
            finally { amnezia.Stop(); File.Delete(path); }
        }
        Console.WriteLine("PASS detailed startup log distinguishes failed SOCKS5 authentication from TLS failure, without credentials");
    }

    private static void CheckAmneziaStartup()
    {
        Assert(AmneziaProxy.ParsePort("{\"status\":\"ok\",\"proxyPort\":10813}") == 10813,
            "Amnezia's active proxy port was not read.");
        Assert(AmneziaProxy.ParsePort("{\"status\":\"ok\",\"proxyPort\":null}") == 0,
            "Amnezia's idle API was treated as unavailable.");
        foreach (string malformed in new[] { "\\", "null", "{}", "{\"status\":\"error\",\"proxyPort\":10808}",
            "{\"status\":\"ok\",\"proxyPort\":99999}", "{\"status\":\"ok\",\"proxyPort\":{} }" })
            Assert(!AmneziaProxy.ParsePort(malformed).HasValue, "An invalid API response became an active proxy.");

        Func<int> unexpected = () => { throw new InvalidOperationException("Unexpected Amnezia startup action."); };
        Assert(AmneziaProxy.EnsureCore(CancellationToken.None, () => 10813, () => unexpected(), unexpected, unexpected) == 10813,
            "An already running proxy was treated as a new startup.");
        int postRequests = 0;
        int port = AmneziaProxy.EnsureCore(CancellationToken.None, () => 0, () => { postRequests++; return null; },
            unexpected, () => 10814);
        Assert(port == 10814 && postRequests == 1, "Idle API did not report completion of the new startup.");
        Assert(AmneziaProxy.EnsureCore(CancellationToken.None, () => null, () => unexpected(), () => 10815, unexpected) == 10815,
            "A missing API did not report startup through the Amnezia window.");
        bool cancelled = false;
        try { AmneziaProxy.EnsureCore(new CancellationToken(true), () => unexpected(), () => unexpected(), unexpected, unexpected); }
        catch (OperationCanceledException) { cancelled = true; }
        Assert(cancelled, "A cancelled connection tried to start Amnezia.");
        using (var pending = new CancellationTokenSource())
        {
            cancelled = false;
            try
            {
                AmneziaProxy.EnsureCore(pending.Token, () => 0, () => null, unexpected,
                    () => { pending.Cancel(); return 10816; });
            }
            catch (OperationCanceledException) { cancelled = true; }
            Assert(cancelled, "A cancelled startup was marked ready to use.");
        }

        var listener = Listen();
        try
        {
            string executable = Assembly.GetExecutingAssembly().Location;
            Assert(SystemTunnel.LocalPortOwner(Endpoint(listener).Port, executable) == Process.GetCurrentProcess().Id,
                "Windows listener ownership did not resolve to the expected executable.");
            Assert(SystemTunnel.LocalPortOwner(Endpoint(listener).Port, "AmneziaVPN.exe") == 0,
                "An unrelated loopback listener was trusted as Amnezia.");
        }
        finally { listener.Stop(); }
        Console.WriteLine("PASS Amnezia autostart selection, cancellation and loopback owner validation");
    }

    private static void CheckAppExclusions()
    {
        string own = Application.ExecutablePath;
        string other = Path.Combine(@"C:\Other", Path.GetFileName(own));
        Assert(AppExclusions.Normalize(new[] { other, other.ToUpperInvariant() }).Length == 1, "Duplicate path.");
        foreach (string invalid in new[] { "game.exe", @"D:\*.exe", @"D:\..\game.exe", @"\\host\game.exe",
            @"D:\file.bat", @"D:\game.exe:other.exe", own })
        {
            bool failed = false;
            try { AppExclusions.Normalize(new[] { invalid }); }
            catch (ProxyFailure) { failed = true; }
            Assert(failed, "Invalid application path allowed.");
        }
        Assert(SystemTunnel.VerifyEngine(SystemTunnel.EnginePath), "Engine checksum mismatch.");
        var serializer = new JavaScriptSerializer();
        string loopback = NetworkInterface.GetAllNetworkInterfaces().First(n => n.NetworkInterfaceType == NetworkInterfaceType.Loopback).Name;
        var creds = new NetworkCredential("fixture", Guid.NewGuid().ToString("N"));
        using (var job = new BrowserSession())
        using (var timeout = new CancellationTokenSource(30000))
        {
            var token = timeout.Token;
            string tun = SystemTunnel.Config(creds, 10808, 18792, "SG VPN fixture", new string[0], loopback,
                apps: new[] { other });
            using (var check = SystemTunnel.Launch(job, SystemTunnel.EnginePath, "check", tun, token))
                Assert(check.WaitForExit(7000) && check.ExitCode == 0, "Engine rejected the process rule.");
            foreach (bool selected in new[] { true, false })
            {
                var config = serializer.Deserialize<Dictionary<string, object>>(SystemTunnel.Config(creds, 10808, 0,
                    null, new string[0], loopback, ipv4Only: true, apps: new[] { selected ? own.ToLowerInvariant() : other }));
                var route = (Dictionary<string, object>)config["route"];
                var rules = (System.Collections.ArrayList)route["rules"];
                var appRule = rules.Cast<Dictionary<string, object>>().Single(rule => rule.ContainsKey("process_path_regex"));
                Assert((string)appRule["inbound"] == "sg-system" && (string)route["final"] == "sg" &&
                    ((System.Collections.ArrayList)appRule["port_range"]).Cast<string>().SequenceEqual(new[] { "1:52", "54:852", "854:65535" }),
                    "The exception must not include DNS, the local proxy or other traffic.");
                ((System.Collections.ArrayList)config["outbounds"])[0] = new { type = "block", tag = "sg" };
                var destination = Listen();
                try
                {
                    int end = Endpoint(destination).Port;
                    int port = RandomPort();
                    config["inbounds"] = new object[] { new { type = "direct", tag = "sg-system", listen = "127.0.0.1",
                        listen_port = port, override_address = "127.0.0.1", override_port = end } };
                    using (var receiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, end)))
                    using (var engine = SystemTunnel.Launch(job, SystemTunnel.EnginePath, "run", serializer.Serialize(config), token))
                    {
                        using (var client = new TcpClient(AddressFamily.InterNetwork))
                        {
                            Assert(WaitFor(() => { try { client.Connect(IPAddress.Loopback, port); return true; }
                                catch (SocketException) { return false; } }, 4000), "App fixture did not bind.");
                            ApplyTimeout(client);
                            Write(client.GetStream(), "test");
                            if (selected)
                            {
                                Assert(WaitFor(destination.Pending, 3200), "Selected process TCP did not go direct.");
                                using (var socket = Accept(destination))
                                    Assert(ReadExact(socket.GetStream(), 4) == "test", "Wrong TCP payload.");
                            }
                            else Assert(Closed(client) && !destination.Pending(), "Unselected path bypassed TCP block.");
                        }
                        using (var sender = new UdpClient(0))
                        {
                            sender.Send(new byte[] { 42 }, 1, new IPEndPoint(IPAddress.Loopback, port));
                            Assert(WaitFor(() => receiver.Available > 0, selected ? 3200 : 700) == selected,
                                "Unexpected UDP routing for selected=" + selected);
                        }
                        Assert(!engine.HasExited, "Test engine stopped unexpectedly.");
                    }
                }
                finally { destination.Stop(); }
            }
        }
        Console.WriteLine("PASS app path validation, TUN configuration and isolated TCP/UDP routing by executable path");
    }

    private static void CheckSystemProfile()
    {
        Assert(SystemTunnel.VerifyEngine(SystemTunnel.EnginePath), "System engine checksum mismatch.");
        TunRoutes.CheckLayout();
        TunSessionGuard.CheckLayout();
        var networkThatStaysOutside = new[] { "10.0.0.0/8", "203.0.113.7/32", "2001:db8::7/128" };
        var ranges = TunRoutes.PublicRoutes(networkThatStaysOutside.Select(TunRoutes.Prefix.Parse)).ToArray();
        foreach (string outside in networkThatStaysOutside)
            Assert(!ranges.Any(prefix => prefix.Contains(TunRoutes.Prefix.Parse(outside))), "Excluded destination is captured: " + outside);
        foreach (string inside in new[] { "1.1.1.1/32", "203.0.113.10/32", "2606:4700::1111/128", "203.0.113.8/32" })
            Assert(ranges.Count(prefix => prefix.Contains(TunRoutes.Prefix.Parse(inside))) == 1, "Expected exactly one active route: " + inside);
        byte[] reply = SystemTunnel.IpQuery().Concat(new byte[] { 0xc0, 12, 0, 1, 0, 1, 0, 0, 0, 30, 0, 4, 203, 0, 113, 10 }).ToArray();
        reply[2] |= 0x80;
        reply[7] = 1;
        Assert(SystemTunnel.IpAnswer(reply, IPAddress.Parse(HttpRelay.UpstreamAddress)), "UDP egress response was not verified.");
        Assert(!SystemTunnel.IpAnswer(reply, IPAddress.Loopback) && !SystemTunnel.IpAnswer(reply.Take(20).ToArray(), IPAddress.Parse(HttpRelay.UpstreamAddress)),
            "A wrong or truncated UDP response was approved.");
        Console.WriteLine("PASS x64 ABI, IPv4/IPv6 route exclusions, UDP egress response validation");

        using (var job = new BrowserSession())
        using (var timeout = new CancellationTokenSource(35000))
        {
            var creds = new NetworkCredential("fixture", Guid.NewGuid().ToString("N"));
            string config = SystemTunnel.Config(creds, 10808, 18792, "SG VPN TUN fixture", new string[0], "Ethernet");
            using (var check = SystemTunnel.Launch(job, SystemTunnel.EnginePath, "check", config, timeout.Token))
                Assert(check.WaitForExit(7000) && check.ExitCode == 0, "sing-box rejected the TUN profile.");
            Console.WriteLine("PASS locked-down in-memory configuration pipe and sing-box TUN profile validation");
            CheckNestedSocks(job, creds, timeout.Token);
            CheckSystemSiteExclusions(job, creds, timeout.Token);
        }
    }

    private static void CheckSiteExclusions()
    {
        string[] sites = SiteExclusions.Parse("HTTPS://Example.test/page?view=work\r\n*.second.test\nexample.test.\nпример.рф");
        Assert(sites.SequenceEqual(new[] { "example.test", "second.test", "xn--e1afmkfd.xn--p1ai" }), "Site normalization or deduplication failed.");
        Assert(SiteExclusions.IsDirect(sites, new Uri("https://sub.example.test/")), "A selected subdomain was not excluded.");
        Assert(!SiteExclusions.IsDirect(sites, new Uri("https://other-example.test/")) &&
            !SiteExclusions.IsDirect(sites, new Uri("https://example.test:8080/")) &&
            !SiteExclusions.IsDirect(new[] { "cloudflare.com" }, new Uri(HttpRelay.CheckUrl)), "Exclusions captured extra traffic.");
        string[] mapped = SiteExclusions.Parse(
            "Portal.Example.test. = 10.0.0.24\nportal.example.test=10.0.0.24\nother.test = FD00:0::24\nexample.test");
        Assert(mapped.SequenceEqual(new[] { "portal.example.test = 10.0.0.24", "other.test = fd00::24", "example.test" }),
            "Site IP overrides were not normalized and deduplicated.");
        var internalAddresses = SiteExclusions.InternalAddresses(mapped);
        Assert(internalAddresses["portal.example.test"].Equals(IPAddress.Parse("10.0.0.24")) &&
            internalAddresses["other.test"].Equals(IPAddress.Parse("fd00::24")) &&
            !internalAddresses.ContainsKey("sub.portal.example.test"), "Site IP overrides were not exact host matches.");
        foreach (string invalidOverride in new[] { "*.portal.test=10.0.0.24", "https://portal.test=10.0.0.24",
            "portal.test=198.51.100.24", "portal.test=10.0.0.24:443", "portal.test=10.0.0.0/8",
            "portal.test=127.0.0.1", "portal.test=::ffff:10.0.0.24", "portal.test=fd00::1%3",
            "portal.test=10.0.0.24\nportal.test=10.0.0.25", HttpRelay.CheckHost + "=10.0.0.24" })
        {
            bool rejected = false;
            try { SiteExclusions.Parse(invalidOverride); }
            catch (ProxyFailure) { rejected = true; }
            Assert(rejected, "An invalid site IP override was accepted.");
        }
        var addresses = SiteExclusions.Parse("10.0.14.31\n198.51.100.9/24\n2001:db8::5");
        Assert(addresses.SequenceEqual(new[] { "10.0.14.31/32", "198.51.100.0/24", "2001:db8::5/128" }) &&
            SiteExclusions.IsDirect(addresses, new Uri("https://[2001:db8::5]/")) &&
            SiteExclusions.IsDirect(addresses, new Uri("https://198.51.100.200/")) &&
            !SiteExclusions.IsDirect(addresses, new Uri("https://198.51.101.200/")) &&
            !SiteExclusions.IsDirect(SiteExclusions.Parse("1.1.1.0/24"), new Uri("https://1.1.1.1/")),
            "IP exclusions or the protected exit address were handled incorrectly.");
        foreach (string invalid in new[] { "10.0.14.31/33", "*", "https://user@example.test", "https://example.test:8080", HttpRelay.CheckHost })
        {
            bool rejected = false;
            try { SiteExclusions.Parse(invalid); }
            catch (ProxyFailure) { rejected = true; }
            Assert(rejected, "An invalid exclusion was accepted.");
        }

        var upstream = Listen();
        var direct = Listen();
        var credential = new NetworkCredential("fixture", "fixture");
        try
        {
            using (var relay = new HttpRelay(credential, Endpoint(upstream), 0, sites,
                (client, target) => client.ConnectAsync("localhost", Endpoint(direct).Port)))
            {
                var server = Task.Run(() =>
                {
                    using (var request = Accept(direct))
                    {
                        var stream = request.GetStream();
                        string header = ReadHeader(stream);
                        Assert(header.StartsWith("GET /hello?test=1 HTTP/1.1\r\nHost: sub.example.test\r\n") &&
                            header.IndexOf("Proxy-Authorization", StringComparison.OrdinalIgnoreCase) < 0,
                            "Direct HTTP sent proxy credentials or the wrong request form.");
                        Write(stream, "HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok");
                    }
                    using (var request = Accept(direct))
                    {
                        var stream = request.GetStream();
                        Assert(ReadExact(stream, 4) == "ping", "Direct CONNECT forwarded a proxy header to the website.");
                        Write(stream, "pong");
                    }
                    using (var request = Accept(upstream))
                    {
                        var stream = request.GetStream();
                        string header = ReadHeader(stream);
                        Assert(header.StartsWith("CONNECT other-example.test:443 "), "An unrelated domain bypassed the proxy.");
                        CheckAuthorization(header, credential);
                        Write(stream, "HTTP/1.1 403 Forbidden\r\nContent-Length: 0\r\n\r\n");
                    }
                });
                using (var client = Local(relay.Port))
                {
                    var stream = client.GetStream();
                    Write(stream, "GET http://sub.example.test/hello?test=1 HTTP/1.1\r\nHost: wrong.test\r\nProxy-Authorization: Basic fixture\r\n\r\n");
                    Assert(ReadHeader(stream).StartsWith("HTTP/1.1 200"), "Direct HTTP request did not get the website response.");
                    Assert(ReadExact(stream, 2) == "ok", "Direct HTTP response body was lost.");
                }
                using (var client = Local(relay.Port))
                {
                    var stream = client.GetStream();
                    Write(stream, "CONNECT gitverse.ru:443 HTTP/1.1\r\nHost: gitverse.ru:443\r\n\r\n");
                    Assert(ReadHeader(stream).StartsWith("HTTP/1.1 200"), "A .ru site did not bypass the HTTP proxy upstream.");
                    Write(stream, "ping");
                    Assert(ReadExact(stream, 4) == "pong", "Direct CONNECT did not relay data.");
                }
                using (var client = Local(relay.Port))
                {
                    var stream = client.GetStream();
                    Write(stream, "CONNECT other-example.test:443 HTTP/1.1\r\nHost: other-example.test:443\r\n\r\n");
                    Assert(ReadHeader(stream).StartsWith("HTTP/1.1 403"), "The normal proxy route was not preserved.");
                }
                Assert(server.Wait(5000), "HTTP exclusion fixtures did not complete.");
            }
        }
        finally { direct.Stop(); upstream.Stop(); }
        Console.WriteLine("PASS site ownership matching, direct HTTP and CONNECT, and upstream isolation");
    }

    private static void CheckIpv4Only()
    {
        var credential = new NetworkCredential("fixture", "fixture");
        var serializer = new JavaScriptSerializer();
        string legacy = SystemTunnel.Config(credential, 10808, 0, null, new[] { "example.test" }, "Ethernet");
        Assert(legacy == SystemTunnel.Config(credential, 10808, 0, null, new[] { "example.test" }, "Ethernet", null, null, false),
            "The disabled IPv4-only option changed an existing caller's configuration.");
        var config = serializer.Deserialize<Dictionary<string, object>>(SystemTunnel.Config(
            credential, 10808, 0, null, new[] { "example.test" }, "Ethernet", null, null, true));
        var route = (Dictionary<string, object>)config["route"];
        var rules = ((System.Collections.IList)route["rules"]).Cast<Dictionary<string, object>>().ToArray();
        var rejection = rules.Last();
        Assert(Convert.ToInt32(rejection["ip_version"]) == 6 && (string)rejection["action"] == "reject" &&
            (bool)rejection["no_drop"], "IPv4-only mode must promptly reject IPv6 after the existing direct and probe rules.");
        Assert(rules.Take(rules.Length - 1).Any(rule => rule.ContainsKey("outbound") &&
            (string)rule["outbound"] == "sg-direct"), "IPv4-only mode lost direct site exclusions.");
        var dns = (Dictionary<string, object>)config["dns"];
        var dnsRules = ((System.Collections.IList)dns["rules"]).Cast<Dictionary<string, object>>().ToArray();
        int exclusion = Array.FindIndex(dnsRules, rule => rule.ContainsKey("server") && (string)rule["server"] == "sg-site-address");
        int suppress = Array.FindIndex(dnsRules, rule => rule.ContainsKey("action") && (string)rule["action"] == "predefined" && !rule.ContainsKey("domain"));
        Assert(exclusion >= 0 && suppress > exclusion, "IPv4-only DNS filtering shadows direct site exclusions.");
        Assert(serializer.Serialize(config["outbounds"]) == serializer.Serialize(
            serializer.Deserialize<Dictionary<string, object>>(legacy)["outbounds"]),
            "IPv4-only mode changed the proxy or authentication chain.");
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35)))
        using (var job = new BrowserSession())
            CheckSystemSiteExclusions(job, credential, timeout.Token, true);
        Console.WriteLine("PASS IPv4-only DNS filtering, legacy compatibility, direct exclusions and final IPv6 rejection");
    }

    private static void CheckSystemSiteExclusions(BrowserSession job, NetworkCredential credential, CancellationToken token, bool ipv4Only = false)
    {
        int dnsPort;
        using (var reservation = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            dnsPort = ((IPEndPoint)reservation.Client.LocalEndPoint).Port;
        int mixedPort = RandomPort();
        var website = Listen();
        var proxyTrap = Listen();
        try
        {
            int sitePort = Endpoint(website).Port;
            string loopback = NetworkInterface.GetAllNetworkInterfaces().First(n => n.NetworkInterfaceType == NetworkInterfaceType.Loopback).Name;
            var serializer = new JavaScriptSerializer();
            var config = serializer.Deserialize<Dictionary<string, object>>(SystemTunnel.Config(
                credential, 10808, 0, null, new[] { "example.test", "cloudflare.com", "127.0.0.1/32",
                    "portal.example.test = 10.0.0.24" }, loopback, null, null, ipv4Only));
            config["inbounds"] = new object[] {
                new { type = "direct", tag = "sg-dns-fixture", listen = "127.0.0.1", listen_port = dnsPort,
                    network = "udp", override_address = TunRoutes.Gateway4, override_port = 53 },
                new { type = "mixed", tag = "sg-system", listen = "127.0.0.1", listen_port = mixedPort }
            };
            var dns = (Dictionary<string, object>)config["dns"];
            var servers = (System.Collections.ArrayList)dns["servers"];
            servers[0] = new { type = "hosts", tag = "sg-dns", predefined = new Dictionary<string, string> {
                { "sub.example.test", "127.0.0.1" }, { "other-example.test", "127.0.0.1" },
                { "auth.gitverse.ru", "127.0.0.1" }, { "gitverse.ru.unrelated.test", "127.0.0.1" },
                { HttpRelay.CheckHost, "127.0.0.1" }, { "portal.example.test", "127.0.0.2" }
            } };
            var outbounds = (System.Collections.ArrayList)config["outbounds"];
            outbounds[0] = ipv4Only
                ? (object)new { type = "socks", tag = "sg", server = "127.0.0.1", server_port = Endpoint(proxyTrap).Port }
                : new { type = "block", tag = "sg" };
            var route = (Dictionary<string, object>)config["route"];
            var rules = (System.Collections.ArrayList)route["rules"];
            ((Dictionary<string, object>)rules[0])["inbound"] = "sg-dns-fixture";
            var directRules = rules.Cast<Dictionary<string, object>>().Where(rule =>
                rule.ContainsKey("outbound") && (string)rule["outbound"] == "sg-direct").ToArray();
            directRules.Single(rule => rule.ContainsKey("domain_suffix"))["port"] = sitePort;
            var mappedRule = directRules.Single(rule => rule.ContainsKey("override_address"));
            Assert((string)mappedRule["domain"] == "portal.example.test" &&
                (string)mappedRule["override_address"] == "10.0.0.24", "The mapped route did not contain the expected internal IP.");
            mappedRule["port"] = sitePort;
            mappedRule["override_address"] = "127.0.0.1";
            rules.Cast<Dictionary<string, object>>().Single(rule => rule.ContainsKey("ip_cidr") &&
                rule.ContainsKey("outbound") && (string)rule["outbound"] == "sg-direct")["port"] = sitePort;

            using (var engine = SystemTunnel.Launch(job, SystemTunnel.EnginePath, "run", serializer.Serialize(config), token))
            {
                Assert(WaitFor(() => !Refuses(mixedPort), 4000), "Site exclusion fixture did not bind.");
                string synthetic = DnsFixtureAddress(dnsPort, "sub.example.test");
                Assert(synthetic.StartsWith("198.19."), "System DNS did not assign a unique address to the excluded site.");
                string zoneAddress = DnsFixtureAddress(dnsPort, "auth.gitverse.ru");
                Assert(zoneAddress.StartsWith("198.19.") && zoneAddress != synthetic, "A .ru subdomain did not get its own direct address.");
                string internalSite = DnsFixtureAddress(dnsPort, "portal.example.test");
                Assert(internalSite.StartsWith("198.19.") && internalSite != synthetic && internalSite != zoneAddress,
                    "The mapped site did not receive its own DNS address.");
                foreach (int queryType in new[] { 64, 65 })
                {
                    byte[] answer = DnsFixtureAnswer(dnsPort, "portal.example.test", queryType);
                    Assert((answer[3] & 15) == 0 && answer[7] == 0, "A mapped site followed public HTTPS/SVCB hints.");
                }
                Assert(DnsFixtureAddress(dnsPort, "other-example.test") == "127.0.0.1" &&
                    DnsFixtureAddress(dnsPort, "gitverse.ru.unrelated.test") == "127.0.0.1" &&
                    DnsFixtureAddress(dnsPort, HttpRelay.CheckHost) == "127.0.0.1", "An unrelated DNS answer or the IP checker was redirected.");
                if (ipv4Only)
                {
                    foreach (int queryType in new[] { 28, 64, 65 })
                    {
                        byte[] answer = DnsFixtureAnswer(dnsPort, "other-example.test", queryType);
                        Assert((answer[3] & 15) == 0 && answer[6] == 0 && answer[7] == 0,
                            "IPv4-only DNS must return NOERROR without records for AAAA, SVCB and HTTPS.");
                    }
                    byte[] excludedV6 = DnsFixtureAnswer(dnsPort, "sub.example.test", 28);
                    Assert((excludedV6[3] & 15) == 0 && excludedV6[7] == 1 &&
                        new IPAddress(excludedV6.Skip(excludedV6.Length - 16).ToArray()).ToString().StartsWith("2001:2:5347:"),
                        "IPv4-only mode suppressed an excluded site's synthetic IPv6 address.");
                    foreach (int queryType in new[] { 64, 65 })
                    {
                        byte[] answer = DnsFixtureAnswer(dnsPort, "sub.example.test", queryType);
                        // The hosts resolver has no HTTPS/SVCB fixture records and returns NXDOMAIN.
                        Assert((answer[3] & 15) == 3, "Excluded HTTPS/SVCB queries did not reach the normal resolver.");
                    }
                }
                if (ipv4Only)
                {
                    using (var client = Local(mixedPort))
                    {
                        var stream = client.GetStream();
                        Write(stream, "CONNECT [2001:db8::17]:443 HTTP/1.1\r\nHost: [2001:db8::17]:443\r\n\r\n");
                        // Mixed listeners may acknowledge CONNECT before dialing. EOF must arrive promptly.
                        byte[] buffer = new byte[1024];
                        try { while (stream.Read(buffer, 0, buffer.Length) > 0) { } }
                        catch (IOException error)
                        {
                            var socketError = error.InnerException as SocketException;
                            Assert(socketError != null && socketError.SocketErrorCode == SocketError.ConnectionReset,
                                "Explicit IPv6 was left waiting instead of rejected.");
                        }
                    }
                    Assert(!proxyTrap.Pending(), "Explicit IPv6 reached the IPRoyal outbound in IPv4-only mode.");
                }
                foreach (string address in new[] { synthetic, zoneAddress, internalSite, "portal.example.test", "127.0.0.1" })
                {
                    var echo = Task.Run(() => { using (var conn = Accept(website)) Write(conn.GetStream(), ReadExact(conn.GetStream(), 4)); });
                    using (var client = Local(mixedPort))
                    {
                        var stream = client.GetStream();
                        Write(stream, "CONNECT " + address + ":" + sitePort + " HTTP/1.1\r\nHost: " + address + ":" + sitePort + "\r\n\r\n");
                        Assert(ReadHeader(stream).Contains(" 200 "), "Synthetic site did not establish a direct tunnel.");
                        Write(stream, "echo");
                        Assert(ReadExact(stream, 4) == "echo", "Synthetic address did not reach the direct website.");
                    }
                    Assert(echo.Wait(5000), "The direct outbound did not reach the fixture website.");
                }
                Task blockedProxy = ipv4Only ? Task.Run(() => { using (var client = Accept(proxyTrap)) { } }) : null;
                using (var client = Local(mixedPort))
                {
                    var stream = client.GetStream();
                    Write(stream, "CONNECT other-example.test:" + sitePort + " HTTP/1.1\r\nHost: other-example.test:" + sitePort + "\r\n\r\ncheck");
                    // The mixed inbound may send a response before closing a blocked CONNECT.
                    var buffer = new byte[256];
                    try { while (stream.Read(buffer, 0, buffer.Length) > 0) { } }
                    catch (IOException error)
                    {
                        var socket = error.InnerException as SocketException;
                        if (socket == null || socket.SocketErrorCode != SocketError.ConnectionReset) throw;
                    }
                }
                if (blockedProxy != null) Assert(blockedProxy.Wait(6000), "An IPv4 site did not retain its proxy route.");
                Assert(!website.Pending(), "A second connection unexpectedly reached the direct website.");
            }
        }
        finally { website.Stop(); proxyTrap.Stop(); }
        Console.WriteLine("PASS sing-box DNS isolation and direct routing for .ru and custom exclusions");
    }

    private static string DnsFixtureAddress(int port, string name)
    {
        byte[] answer = DnsFixtureAnswer(port, name, 1);
        Assert(answer.Length >= 16 && answer[7] == 1, "The DNS fixture returned no address.");
        return new IPAddress(answer.Skip(answer.Length - 4).ToArray()).ToString();
    }

    private static byte[] DnsFixtureAnswer(int port, string name, int queryType)
    {
        var packet = new List<byte> { 5, 2, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (string label in name.Split('.'))
        {
            packet.Add((byte)label.Length);
            packet.AddRange(Encoding.ASCII.GetBytes(label));
        }
        packet.AddRange(new byte[] { 0, (byte)(queryType >> 8), (byte)queryType, 0, 1 });
        using (var client = new UdpClient())
        {
            client.Client.ReceiveTimeout = 5000;
            client.Connect(IPAddress.Loopback, port);
            client.Send(packet.ToArray(), packet.Count);
            var sender = new IPEndPoint(IPAddress.Any, 0);
            byte[] answer = client.Receive(ref sender);
            Assert(answer.Length >= 12 && answer[0] == 5 && answer[1] == 2, "The DNS fixture returned a malformed answer.");
            return answer;
        }
    }

    private static void CheckNestedSocks(BrowserSession job, NetworkCredential creds, CancellationToken token)
    {
        int outer = RandomPort(), inner = RandomPort(), local = RandomPort();
        string json = "{\"log\":{\"disabled\":true},\"inbounds\":[{\"type\":\"mixed\",\"listen\":\"127.0.0.1\",\"listen_port\":";
        string tail = "}],\"outbounds\":[{\"type\":\"direct\",\"tag\":\"direct\"}]}";
        string outerProfile = json + outer + tail;
        string innerProfile = json + inner + ",\"users\":[{\"username\":\"fixture\",\"password\":\"" + creds.Password + "\"}]" + tail;
        string sgProfile = SystemTunnel.Config(creds, outer, local, null)
            .Replace(HttpRelay.UpstreamAddress, "127.0.0.1").Replace("\"server_port\":" + SystemTunnel.SocksPort, "\"server_port\":" + inner);
        using (var p1 = SystemTunnel.Launch(job, SystemTunnel.EnginePath, "run", outerProfile, token))
        using (var p2 = SystemTunnel.Launch(job, SystemTunnel.EnginePath, "run", innerProfile, token))
        using (var p3 = SystemTunnel.Launch(job, SystemTunnel.EnginePath, "run", sgProfile, token))
        {
            Assert(WaitFor(() => !Refuses(local), 3500), "Nested SOCKS fixture did not bind.");
            var service = Listen();
            try
            {
                Task echo = Task.Run(() => { using (var conn = Accept(service)) Write(conn.GetStream(), ReadExact(conn.GetStream(), 5)); });
                using (var client = Local(local))
                {
                    var stream = client.GetStream();
                    SocksCommand(stream, 1, Endpoint(service).Port);
                    Write(stream, "hello");
                    Assert(ReadExact(stream, 5) == "hello", "Nested SOCKS TCP data was lost.");
                }
                Assert(echo.Wait(5000), "TCP fixture stopped without an echo.");
            }
            finally { service.Stop(); }

            using (var responder = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            using (var control = Local(local))
            {
                responder.Client.ReceiveTimeout = socket.Client.ReceiveTimeout = 4500;
                var echo = Task.Run(() =>
                {
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    byte[] payload = responder.Receive(ref remote);
                    responder.Send(payload, payload.Length, remote);
                });
                int relay = SocksCommand(control.GetStream(), 3, ((IPEndPoint)socket.Client.LocalEndPoint).Port);
                int udpTarget = ((IPEndPoint)responder.Client.LocalEndPoint).Port;
                var payloadOut = new byte[] { 0, 0, 0, 1, 127, 0, 0, 1, (byte)(udpTarget >> 8), (byte)udpTarget, 34, 17 };
                socket.Connect(IPAddress.Loopback, relay);
                socket.Send(payloadOut, payloadOut.Length);
                var sender = new IPEndPoint(IPAddress.Any, 0);
                Assert(socket.Receive(ref sender).SequenceEqual(payloadOut), "Nested SOCKS UDP data was lost.");
                Assert(echo.Wait(5000), "UDP fixture stopped without an echo.");
            }
        }
        Console.WriteLine("PASS two SOCKS5 hops carried TCP and UDP with IPRoyal-equivalent authentication");
    }

    private static int RandomPort()
    {
        var listener = Listen();
        try { return Endpoint(listener).Port; }
        finally { listener.Stop(); }
    }

    private static int SocksCommand(Stream stream, byte command, int port)
    {
        byte[] hello = { 5, 1, 0 };
        stream.Write(hello, 0, hello.Length);
        Assert(stream.ReadByte() == 5 && stream.ReadByte() == 0, "SOCKS method negotiation failed.");
        byte[] request = { 5, command, 0, 1, 127, 0, 0, 1, (byte)(port >> 8), (byte)port };
        stream.Write(request, 0, request.Length);
        Assert(stream.ReadByte() == 5 && stream.ReadByte() == 0 && stream.ReadByte() == 0 && stream.ReadByte() == 1, "SOCKS command failed.");
        ReadExact(stream, 4);
        int high = stream.ReadByte(), low = stream.ReadByte();
        return high * 256 + low;
    }

    private static void CheckVault()
    {
        string key = Credentials.Target + "/Test/" + Guid.NewGuid().ToString("N");
        string secret = Guid.NewGuid().ToString("N");
        try
        {
            Assert(Credentials.Read(key) == null, "The test credential should start absent.");
            Credentials.Save("sg-test-user", secret, key, Credentials.Profile);
            ProxyProfile profile;
            var saved = Credentials.Read(key, out profile);
            Assert(profile != null && profile.Format() == "203.0.113.10|3128|1080", "The proxy profile was not stored with the credential.");
            Assert(saved != null && saved.UserName == "sg-test-user" && saved.Password == secret, "Credential Manager round-trip failed.");
        }
        finally { Credentials.Delete(key); }
        Assert(Credentials.Read(key) == null, "The test credential should be removed.");
        Console.WriteLine("PASS Windows Credential Manager read/write/delete");
    }

    private static void CheckRelay()
    {
        var mock = Listen();
        var occupied = Listen();
        var credential = new NetworkCredential("sg-test-user", Guid.NewGuid().ToString("N"));
        int port;
        try
        {
            using (var relay = new HttpRelay(credential, Endpoint(mock), Endpoint(occupied).Port))
            {
                port = relay.Port;
                Assert(port != Endpoint(occupied).Port, "Occupied port was not skipped.");
                var server = Task.Run(() =>
                {
                    using (var incoming = Accept(mock))
                    {
                        NetworkStream stream = incoming.GetStream();
                        string header = ReadHeader(stream);
                        Assert(header.StartsWith("CONNECT example.test:443 HTTP/1.1\r\n"), "CONNECT target was lost.");
                        CheckAuthorization(header, credential);
                        Write(stream, "HTTP/1.1 200 Connected\r\n\r\nworld");
                        Assert(ReadExact(stream, 5) == "hello", "CONNECT request bytes were lost.");
                    }
                    using (var incoming = Accept(mock))
                    {
                        NetworkStream stream = incoming.GetStream();
                        string header = ReadHeader(stream);
                        Assert(header.StartsWith("POST http://example.test/path HTTP/1.1\r\n"), "Absolute HTTP target was lost.");
                        CheckAuthorization(header, credential);
                        Assert(!header.Contains("client-provided"), "The local client overrode provider authentication.");
                        Assert(ReadExact(stream, 5) == "world", "HTTP request body was lost.");
                        Write(stream, "HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK");
                    }
                });
                using (var client = Local(port))
                {
                    var stream = client.GetStream();
                    Write(stream, "CONNECT example.test:443 HTTP/1.1\r\nHost: example.test:443\r\n\r\nhello");
                    Assert(ReadHeader(stream).Contains(" 200 "), "The client did not receive a successful CONNECT.");
                    Assert(ReadExact(stream, 5) == "world", "CONNECT response bytes were lost.");
                }
                using (var client = Local(port))
                {
                    var stream = client.GetStream();
                    Write(stream, "POST http://example.test/path HTTP/1.1\r\nHost: example.test\r\nContent-Length: 5\r\n" +
                        "Proxy-Authorization: client-provided\r\n\r\nworld");
                    Assert(ReadHeader(stream).Contains(" 200 ") && ReadExact(stream, 2) == "OK", "HTTP response failed.");
                }
                Assert(server.Wait(8000), "Mock upstream did not complete.");
                using (var client = Local(port))
                {
                    Write(client.GetStream(), "GET / HTTP/1.1\r\nHost: localhost\r\n\r\n");
                    Assert(ReadHeader(client.GetStream()).Contains(" 400 "), "Origin-form request was accepted.");
                }
                using (var client = Local(port))
                {
                    relay.Dispose();
                    Assert(Closed(client), "Existing connection survived shutdown.");
                }
            }
            Assert(WaitFor(() => Refuses(port), 3500), "Local proxy listener survived shutdown.");
            using (var local = Local(Endpoint(occupied).Port))
                Assert(occupied.Pending(), "The unrelated listener was changed.");
        }
        finally { occupied.Stop(); mock.Stop(); }
        Console.WriteLine("PASS loopback port collision, HTTP forwarding, CONNECT, isolated shutdown");
    }

    private static void CheckFailure()
    {
        var mock = Listen();
        var address = Endpoint(mock);
        using (var relay = new HttpRelay(new NetworkCredential("test", Guid.NewGuid().ToString("N")), address, 0))
        {
            try
            {
                var server = Task.Run(() =>
                {
                    using (var incoming = Accept(mock))
                    {
                        ReadHeader(incoming.GetStream());
                        Write(incoming.GetStream(), "HTTP/1.1 407 Proxy Authentication Required\r\nConnection: close\r\n\r\n");
                    }
                });
                Assert(ExpectFailure(relay).Contains("407"), "Wrong-password message missing.");
                Assert(server.Wait(5000), "Authentication test server did not complete.");
            }
            finally { mock.Stop(); }
            Assert(ExpectFailure(relay).Contains("недоступен"), "Unavailable proxy message missing.");
        }
        Console.WriteLine("PASS wrong-password and unavailable-proxy messages");
    }

    private static void CheckProviderRejection()
    {
        using (var relay = new HttpRelay(new NetworkCredential("sgvpn-unconfigured", Guid.NewGuid().ToString("N"))))
        {
            Assert(ExpectFailure(relay).Contains("407"), "Live IPRoyal did not return 407 for deliberately invalid credentials.");
        }
        Console.WriteLine("PASS live IPRoyal wrong-password response 407");
    }

    private static void CheckSavedAccount()
    {
        NetworkCredential credential = Credentials.Read();
        Assert(credential != null, "The user has not entered IPRoyal credentials in Windows Credential Manager.");
        ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12;
        using (var relay = new HttpRelay(credential))
        {
            var result = relay.CheckExit(CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine("IP " + result.Address + " / country " + (result.Country ?? "unavailable"));
            Assert(result.Address == HttpRelay.UpstreamAddress && result.Country == "SG", "The proxy exit did not match the requested IP and country.");
        }
    }

    private static void CheckConcurrentRelayShutdown()
    {
        var upstream = Listen();
        try
        {
            for (int attempt = 0; attempt < 32; attempt++)
            {
                using (var relay = new HttpRelay(new NetworkCredential("fixture", "fixture"), Endpoint(upstream), 0))
                using (var client = Local(relay.Port))
                {
                    relay.Dispose();
                    Assert(Refuses(relay.Port), "The HTTP listener remained reachable after shutdown.");
                }
            }
        }
        finally { upstream.Stop(); }
        Console.WriteLine("PASS relay shutdown during concurrent client acceptance");
    }

    private static string ExpectFailure(HttpRelay relay)
    {
        try { relay.CheckAuthentication(CancellationToken.None).GetAwaiter().GetResult(); }
        catch (ProxyFailure error) { return error.Message; }
        throw new InvalidOperationException("The proxy check unexpectedly succeeded.");
    }

    private static void CheckCrash()
    {
        string testFile = Path.Combine(Path.GetTempPath(), "SGVpn-Test-" + Guid.NewGuid().ToString("N") + ".txt");
        using (var process = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--crash-host \"" + testFile + "\"")
            { UseShellExecute = false, CreateNoWindow = true }))
        {
            try
            {
                Assert(WaitFor(() => File.Exists(testFile) && new FileInfo(testFile).Length > 0, 10000), "Crash-test host did not start a relay and a job.");
                var details = File.ReadAllText(testFile).Split(' ');
                int port = Int32.Parse(details[0]);
                int childId = Int32.Parse(details[1]);
                using (var child = Process.GetProcessById(childId))
                using (var socket = Local(port))
                {
                    process.Kill();
                    Assert(process.WaitForExit(5000), "Crash-test host did not exit.");
                    Assert(child.WaitForExit(5000), "The job process survived the host crash.");
                    Assert(Closed(socket) && WaitFor(() => Refuses(port), 3500), "The loopback proxy survived the host crash.");
                }
            }
            finally
            {
                if (!process.HasExited) process.Kill();
                File.Delete(testFile);
            }
        }
        Console.WriteLine("PASS forced termination releases loopback and stops the process job");
    }

    private static void RunCrashHost(string path)
    {
        using (var relay = new HttpRelay(new NetworkCredential("test", Guid.NewGuid().ToString("N"))))
        using (var browser = new BrowserSession())
        {
            var known = Process.GetProcessesByName("SGVpnChecks").Select(p => p.Id).ToArray();
            string executable = Assembly.GetExecutingAssembly().Location;
            browser.Start(executable, new StringBuilder("\"" + executable + "\" --hold"));
            int child = Process.GetProcessesByName("SGVpnChecks").First(p => !known.Contains(p.Id)).Id;
            File.WriteAllText(path, relay.Port + " " + child);
            Thread.Sleep(60000);
        }
    }

    private sealed class AssistantTestWindow : Form
    {
        protected override bool ShowWithoutActivation { get { return true; } }
    }

    private static void CheckAssistantShutdown()
    {
        string resources = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            @"WindowsApps\OpenAI.Codex_test\app\resources");
        Assert(AssistantProcesses.Matches("chatgpt", @"C:\apps\ChatGPT.exe", "Codex") &&
            AssistantProcesses.Matches("codex", Path.Combine(resources, "codex.exe"), null) &&
            AssistantProcesses.Matches("node_repl", Path.Combine(resources, @"cua_node\bin\node_repl.exe"), null) &&
            AssistantProcesses.Matches("antigravity", @"C:\apps\Antigravity.exe", "Antigravity") &&
            AssistantProcesses.Matches("agy", @"C:\apps\agy\bin\agy.exe", null) &&
            AssistantProcesses.Matches("language_server", @"C:\apps\antigravity\resources\bin\language_server.exe", null),
            "A supported assistant process was missed.");
        Assert(!AssistantProcesses.Matches("chatgpt", @"C:\apps\ChatGPT.exe", "ChatGPT") &&
            !AssistantProcesses.Matches("node_repl", @"C:\apps\node_repl.exe", null) &&
            !AssistantProcesses.Matches("language_server", @"C:\apps\language_server.exe", null) &&
            !AssistantProcesses.Matches("codex-windows-sandbox-service", Path.Combine(resources, "service.exe"), null) &&
            !AssistantProcesses.Matches("codex", @"C:\other\codex.exe", null),
            "A foreign or system process was selected.");
        var fixtures = new List<Process>();
        try
        {
            foreach (string argument in new[] { "--assistant-window", "--hold", "--hold" })
                fixtures.Add(Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, argument)
                    { UseShellExecute = false, CreateNoWindow = true }));
            Assert(WaitFor(() => { fixtures[0].Refresh(); return fixtures[0].MainWindowHandle != IntPtr.Zero; }, 6000),
                "The test window did not open.");
            Assert(AssistantProcesses.CloseTargets(fixtures.Take(2).ToArray()), "The assistants did not exit.");
            Assert(fixtures[0].HasExited && fixtures[0].ExitCode == 0 && fixtures[1].HasExited &&
                !fixtures[2].HasExited, "Window close, background termination or process isolation failed.");
        }
        finally
        {
            foreach (var process in fixtures)
            {
                if (!process.HasExited) process.Kill();
                process.Dispose();
            }
        }
        Console.WriteLine("PASS assistant window closed normally, background process stopped, unrelated process left running");
    }

    private static void CheckUi()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var clients = new DesktopClientStatus();
        var incomplete = (ProcessModule)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(ProcessModule));
        foreach (string name in new[] { "chatgpt", "language_server" })
        {
            Assert(DesktopClientStatus.ReadIdentity(name, incomplete) == null &&
                DesktopClientStatus.ReadIdentity(name, null) == null, "Missing module information must be handled safely.");
        }
        var unavailable = new DesktopClientStatus();
        unavailable.Observe("chatgpt", DesktopClientStatus.ReadIdentity("chatgpt", incomplete), true);
        Assert(unavailable.Codex == ClientState.Unknown, "An unreadable module must not be reported as a confirmed client.");
        unavailable.Observe("codex", null, false);
        unavailable.Observe("chatgpt", null, true);
        Assert(unavailable.Codex == ClientState.Background, "An unreadable module masked a known background process.");
        clients.Observe("chatgpt", "ChatGPT", true);
        clients.Observe("language_server", @"C:\other\language_server.exe", false);
        Assert(clients.Codex == ClientState.Stopped && clients.Antigravity == ClientState.Stopped,
            "An unrelated process was mistaken for a client.");
        clients.Observe("codex", null, false);
        clients.Observe("language_server", @"C:\apps\antigravity\resources\bin\language_server.exe", false);
        Assert(clients.Codex == ClientState.Background && clients.Antigravity == ClientState.Background,
            "Background clients were not detected.");
        clients.Observe("chatgpt", "Codex", true);
        clients.Observe("antigravity", null, true);
        clients.Observe("codex", null, false);
        clients.Observe("agy", null, false);
        Assert(clients.Codex == ClientState.Open && clients.Antigravity == ClientState.Open,
            "Background processes masked an open client.");
        var modeField = typeof(SgWindow).GetField("mode", instance);
        using (var http = new SgWindow(connectHttp: true))
            Assert(((ComboBox)modeField.GetValue(http)).SelectedIndex == 0,
                "The HTTP launch option did not select the HTTP-only mode.");
        using (var diagnostics = new AntigravityCheckWindow(null, "HTTPS через системный режим SG VPN"))
        {
            CheckBounds(diagnostics);
            Assert(diagnostics.Controls.OfType<ListView>().Single().Columns.Count == 3, "DNS or HTTPS results are missing.");
        }
        Application.EnableVisualStyles();
        using (var window = new SgWindow())
        using (var system = new SgWindow(true))
        using (var credentials = new CredentialDialog())
        using (var sites = new SiteExclusionsDialog(() => new[] { "sample.test", "198.51.100.9" }))
        {
            CheckBounds(window);
            CheckBounds(system);
            CheckBounds(credentials);
            CheckBounds(sites);
            var updates = window.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<Button>())
                .Single(button => button.Text == "Проверить обновления");
            Assert(updates.Enabled && TextRenderer.MeasureText(updates.Text, updates.Font).Width + 16 < updates.Width,
                "The update button is blocked or clipped at launch.");
            var exceptions = window.Controls.OfType<Button>().Single(control => control.Text == "Исключения");
            Assert(exceptions.ContextMenuStrip.Items.Cast<ToolStripItem>().Select(item => item.Text)
                .SequenceEqual(new[] { "Сайты и IP-адреса", "Приложения" }) &&
                sites.Controls.OfType<TextBox>().Any(control => control.Multiline), "Site exclusions are not editable in the UI.");
            CheckAppDialog();
            var editor = sites.Controls.OfType<TextBox>().Single();
            var import = sites.Controls.OfType<Button>().Single(control => control.Text == "Импорт из Amnezia");
            editor.Lines = new[] { "local.test", "sample.test" };
            var click = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
            click.Invoke(import, new object[] { EventArgs.Empty });
            click.Invoke(import, new object[] { EventArgs.Empty });
            Assert(editor.Lines.SequenceEqual(new[] { "local.test", "sample.test", "198.51.100.9/32" }) &&
                sites.DialogResult == DialogResult.None, "Import lost changes, duplicated an entry, or saved the dialog.");
            Assert(sites.Controls.OfType<Button>().Where(button => button != import).All(button =>
                !button.Bounds.IntersectsWith(import.Bounds)) &&
                TextRenderer.MeasureText(import.Text, import.Font).Width + 16 <= import.Width, "The import button does not fit.");
            Assert(window.Text == "SG VPN" && window.AcceptButton != null, "Missing main form title or default action.");
            var mode = (ComboBox)modeField.GetValue(window);
            Assert(mode.SelectedItem as string == "Все приложения · встроенный туннель", "A normal launch did not select the built-in mode.");
            Assert(mode.Items.Contains("Все приложения · прокси AmneziaVPN"), "The legacy system mode was removed.");
            CheckConnectionSettings(window, mode);
            var clientPanel = (Panel)typeof(SgWindow).GetField("clientPanel", instance).GetValue(window);
            var closeHelpers = clientPanel.Controls.OfType<SoftButton>().Single(button => button.Text == "Закрыть помощников");
            Assert(clientPanel.Controls.OfType<PictureBox>().Count(icon => icon.Image != null) == 2 &&
                TextRenderer.MeasureText(closeHelpers.Text, closeHelpers.Font).Width + 32 <= closeHelpers.Width,
                "Missing assistant icons or clipped close action.");
            foreach (Control child in clientPanel.Controls)
                Assert(clientPanel.Controls.Cast<Control>().All(other => other == child || !child.Bounds.IntersectsWith(other.Bounds)),
                    "Assistant controls overlap.");
            var diagnosticsButton = window.Controls.OfType<SoftButton>().Single(button => button.Text == "Проверить DNS и Antigravity");
            foreach (int selected in new[] { 0, 1, 2 })
            {
                mode.SelectedIndex = selected;
                Assert(clientPanel.Top > diagnosticsButton.Bottom && window.ClientRectangle.Contains(clientPanel.Bounds),
                    "Client statuses overlap diagnostics or leave the main form.");
            }
            foreach (var label in clientPanel.Controls.OfType<Label>())
                foreach (string text in label.AccessibleName == null ? new[] { label.Text } :
                    new[] { label.Text, "Не запущен", "Не определён", "Открыт", "В фоне" })
                    Assert(TextRenderer.MeasureText(text, label.Font).Width <= label.Width,
                        "A client status is clipped.");
            mode.SelectedIndex = 1;
            using (var profile = new TransportProfileDialog("Германия")) CheckBounds(profile);
            var recovery = window.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<Button>())
                .Single(button => button.Text == "Снять блокировку");
            var sidebar = recovery.Parent;
            var version = sidebar.Controls.OfType<Label>()
                .Single(label => label.Text == "Версия " + ReleaseUpdate.InstalledVersion.ToString(3));
            Assert(TextRenderer.MeasureText(version.Text, version.Font).Width <= version.Width &&
                sidebar.Controls.OfType<Label>().Where(label => label != version).All(label =>
                    !label.Bounds.IntersectsWith(version.Bounds)), "The version label is clipped or overlaps another label.");
            // Check the button's visibility independently of the form being hidden in the test.
            window.Controls.Remove(sidebar);
            try
            {
                Assert(recovery.Visible && recovery.Enabled, "Network recovery is unavailable in the idle Amnezia mode.");
                Assert(version.Visible, "The version label is hidden at launch.");
                mode.SelectedIndex = 0;
                Assert(recovery.Visible && recovery.Enabled, "The HTTP mode hid or disabled network recovery.");
            }
            finally { window.Controls.Add(sidebar); }
            Assert(((ComboBox)modeField.GetValue(system)).SelectedItem as string == "Все приложения · встроенный туннель",
                "Elevated handoff did not select the system mode.");
            Assert(credentials.Controls.OfType<TextBox>().Count() == 5 &&
                credentials.Controls.OfType<TextBox>().Any(control => control.UseSystemPasswordChar), "Password field is not masked.");
        }
        Console.WriteLine("PASS WinForms controls, bounds and masked first-run password");
    }

    private static void CheckConnectionSettings(SgWindow window, ComboBox mode)
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var windowType = typeof(SgWindow);
        var settings = (ConnectionSettingsDialog)mode.Parent;
        var open = window.Controls.OfType<SoftButton>().Single(button => button.Text == "Настройки");
        var import = settings.Controls.OfType<SoftButton>().Single(button => button.Text == "Импорт профиля");
        var credentials = settings.Controls.OfType<SoftButton>().Single(button => button.Text == "Учётные данные IPRoyal");
        var timeZone = settings.Controls.OfType<CheckBox>().Single(checkBox => checkBox.Text.StartsWith("Часовой пояс Windows"));
        var tunnelOptions = settings.Controls.OfType<Panel>().Single();
        var selectors = tunnelOptions.Controls.OfType<ComboBox>().Select(control => control.AccessibleName).ToArray();
        Assert(selectors.Contains("Страна входного туннеля") && selectors.Contains("Протокол входного туннеля") &&
            selectors.Contains("Выход через VPN"), "The carrier and IPv6 selectors are missing from settings.");
        Assert(!window.Controls.Contains(mode) && !window.Controls.Contains(import) && !window.Controls.Contains(timeZone),
            "Connection options remained on the main form.");
        foreach (var button in window.Controls.OfType<SoftButton>().Where(button => button.Top == open.Top))
            Assert(TextRenderer.MeasureText(button.Text, button.Font).Width + 28 <= button.Width,
                "A main toolbar button is clipped: " + button.Text);

        int visits = 0;
        Exception error = null;
        using (var timer = new System.Windows.Forms.Timer { Interval = 50 })
        {
            timer.Tick += delegate
            {
                timer.Stop();
                try
                {
                    Assert(settings.Visible && ReferenceEquals(windowType.GetProperty("SettingsOwner", instance)
                        .GetValue(window, null), settings), "The settings button or dialog owner is wrong.");
                    if (++visits == 1)
                    {
                        Assert(import.Visible && credentials.Enabled && timeZone.Enabled && tunnelOptions.Visible,
                            "Built-in mode lost its settings.");
                        CheckBounds(settings);
                        int expandedHeight = settings.ClientSize.Height;
                        mode.SelectedIndex = 0;
                        Assert(!import.Visible && !tunnelOptions.Visible && settings.ClientSize.Height < expandedHeight &&
                            settings.ClientRectangle.Contains(timeZone.Bounds), "Changing to HTTP did not update settings.");
                    }
                    else
                    {
                        Assert(mode.SelectedIndex == 0, "Reopening settings lost the current selection.");
                        mode.SelectedIndex = 1;
                        windowType.GetField("verified", instance).SetValue(window, new ExitInfo("198.51.100.9", "SG"));
                        windowType.GetMethod("RefreshControls", instance).Invoke(window, null);
                        Assert(!mode.Enabled && !credentials.Enabled && !import.Enabled && !timeZone.Enabled &&
                            tunnelOptions.Controls.OfType<ComboBox>().All(control => !control.Enabled),
                            "An active session allowed connection settings to change.");
                        CheckBounds(settings);
                    }
                }
                catch (Exception failure) { error = failure; }
                finally { settings.Close(); }
            };
            var click = typeof(Control).GetMethod("OnClick", instance);
            for (int visit = 0; visit < 2; visit++)
            {
                timer.Start();
                click.Invoke(open, new object[] { EventArgs.Empty });
                if (error != null) throw error;
                Assert(!settings.Visible, "Closing settings did not return to the main form.");
            }
        }
        windowType.GetField("verified", instance).SetValue(window, null);
        windowType.GetMethod("RefreshControls", instance).Invoke(window, null);
        Assert(visits == 2, "Settings could not be opened again.");
        Console.WriteLine("PASS settings button, mode switching, reopening, child owner and session edit guards");
    }

    private static void CheckTrayLifecycle()
    {
        const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
        var windowType = typeof(SgWindow);
        var relayField = windowType.GetField("relay", instance);
        using (var window = new SgWindow())
        using (var relay = new HttpRelay(new NetworkCredential("fixture", "fixture")))
        {
            relayField.SetValue(window, relay);
            Assert(window.Handle != IntPtr.Zero, "Could not create the test window handle.");
            window.Close();
            var tray = (NotifyIcon)windowType.GetField("trayIcon", instance).GetValue(window);
            Assert(!window.IsDisposed && !window.Visible && tray.Visible, "Window close did not hide SG VPN in the tray.");
            Assert(!Refuses(relay.Port), "Window close interrupted the running connection.");
            var trayExit = tray.ContextMenuStrip.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "Закрыть");
            trayExit.PerformClick();
            Assert(window.IsDisposed && Refuses(relay.Port), "Tray exit did not stop the connection and close the app.");
        }

        using (var window = new SgWindow())
        using (var relay = new HttpRelay(new NetworkCredential("fixture", "fixture")))
        using (var pending = new CancellationTokenSource())
        {
            relayField.SetValue(window, relay);
            windowType.GetField("pending", instance).SetValue(window, pending);
            var buttons = window.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<Button>()).ToArray();
            var close = buttons.Single(button => button.Text == "Закрыть");
            var recovery = buttons.Single(button => button.Text == "Снять блокировку");
            Assert(close.Enabled && !close.Bounds.IntersectsWith(recovery.Bounds), "The close button cannot be used as a separate action.");
            Assert(window.Handle != IntPtr.Zero, "Could not create the test window handle.");
            typeof(Control).GetMethod("OnClick", instance).Invoke(close, new object[] { EventArgs.Empty });
            Assert(!window.IsDisposed && pending.IsCancellationRequested && Refuses(relay.Port),
                "Explicit exit did not request cancellation and wait for pending cleanup.");
            windowType.GetMethod("FinishOperation", instance).Invoke(window, new object[] { pending });
            Assert(window.IsDisposed, "The app stayed open after pending cleanup finished.");
        }
        Console.WriteLine("PASS tray close keeps the connection, explicit exit stops it and waits for pending cleanup");
    }

    private static void CheckAppDialog()
    {
        string path = Path.Combine(Path.GetTempPath(), "sg-app-test-" + Guid.NewGuid().ToString("N") + ".txt");
        var click = typeof(Control).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic);
        try
        {
            using (var dialog = new AppExclusionsDialog(path))
            {
                CheckBounds(dialog);
                dialog.AddPaths(new[] { @"C:\Games\Demo\Launcher.exe", @"C:\Games\Demo\Game.exe", @"C:\games\demo\GAME.EXE" });
                var list = dialog.Controls.OfType<ListView>().Single();
                Assert(list.Items.Count == 2, "Duplicate app in the list.");
                list.CreateControl();
                var handle = list.Handle;
                list.Items[0].Selected = true;
                click.Invoke(dialog.Controls.OfType<Button>().Single(b => b.Text == "Убрать из списка"), new object[] { EventArgs.Empty });
                Assert(list.Items.Count == 1 && !File.Exists(path), "Removing an app changed the saved list too soon.");
                click.Invoke(dialog.Controls.OfType<Button>().Single(b => b.Text == "Сохранить"), new object[] { EventArgs.Empty });
            }
            Assert(AppExclusions.Read(path).SequenceEqual(new[] { @"C:\Games\Demo\Game.exe" }), "Wrong saved list.");
            using (var dialog = new AppExclusionsDialog(path))
            {
                dialog.AddPaths(new[] { SystemTunnel.EnginePath });
                Assert(dialog.Controls.OfType<ListView>().Single().Items.Count == 2, "Could not reload the saved list.");
            }
            Assert(AppExclusions.Read(path).Length == 1, "Cancel changed the saved list.");
            Console.WriteLine("PASS application exceptions dialog add, deduplicate, remove, save, reopen and cancel");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static void CheckBounds(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            Assert(parent.ClientRectangle.Contains(child.Bounds), "Control fell outside the form: " + child.Text);
            CheckBounds(child);
        }
    }

    private static TcpListener Listen()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.ExclusiveAddressUse = true;
        listener.Start();
        return listener;
    }

    private static IPEndPoint Endpoint(TcpListener listener) { return (IPEndPoint)listener.LocalEndpoint; }

    private static TcpClient Local(int port)
    {
        var client = new TcpClient(IPAddress.Loopback.ToString(), port);
        ApplyTimeout(client);
        return client;
    }

    private static TcpClient Accept(TcpListener listener)
    {
        Assert(WaitFor(listener.Pending, 5000), "Mock upstream timed out waiting for the relay.");
        var client = listener.AcceptTcpClient();
        ApplyTimeout(client);
        return client;
    }

    private static void ApplyTimeout(TcpClient client) { client.ReceiveTimeout = client.SendTimeout = 4500; }

    private static bool Closed(TcpClient client)
    {
        try { return client.GetStream().ReadByte() == -1; }
        catch (IOException error)
        {
            var socketError = error.InnerException as SocketException;
            return socketError != null && socketError.SocketErrorCode == SocketError.ConnectionReset;
        }
    }

    private static bool Refuses(int port)
    {
        try { using (Local(port)) return false; }
        catch (SocketException error) { return error.SocketErrorCode == SocketError.ConnectionRefused; }
    }

    private static string ReadHeader(Stream stream)
    {
        var header = new StringBuilder();
        while (header.Length < 16384)
        {
            int next = stream.ReadByte();
            Assert(next >= 0, "Unexpected EOF reading header.");
            header.Append((char)next);
            int size = header.Length;
            if (size >= 4 && header[size - 4] == '\r' && header[size - 3] == '\n' &&
                header[size - 2] == '\r' && header[size - 1] == '\n') return header.ToString();
        }
        throw new IOException("Mock HTTP header limit exceeded.");
    }

    private static string ReadExact(Stream stream, int length)
    {
        var result = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            int next = stream.ReadByte();
            Assert(next >= 0, "Unexpected EOF reading payload.");
            result.Append((char)next);
        }
        return result.ToString();
    }

    private static void Write(Stream output, string value)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(value);
        output.Write(bytes, 0, bytes.Length);
    }

    private static void CheckAuthorization(string header, NetworkCredential credential)
    {
        string expected = "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(credential.UserName + ":" + credential.Password));
        Assert(header.Split(new[] { "\r\n" }, StringSplitOptions.None).Count(line => line == expected) == 1, "Provider Basic authentication missing.");
    }

    private static bool WaitFor(Func<bool> condition, int milliseconds)
    {
        var timer = Stopwatch.StartNew();
        do
        {
            if (condition()) return true;
            Thread.Sleep(40);
        } while (timer.ElapsedMilliseconds < milliseconds);
        return false;
    }

    private static void Assert(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }
}
