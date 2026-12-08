using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class EmbeddedAmnezia
{
    internal const string EngineHash = "926BFEA2CE48A247D6A7CE4CF641980E416202D5E40FE4EE5C949089ACE0E197";
    private const int MaxProfileSize = 32768;
    internal static readonly string ProfileDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SG VPN Public");
    private static string ProfilePath { get { return Path.Combine(ProfileDirectory, "AmneziaWG.dpapi"); } }
    internal static string EnginePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine", "SGVpnAwg.exe"); } }
    internal static bool HasLegacyProfile { get { return File.Exists(ProfilePath); } }

    internal readonly Dictionary<string, object> Outbound;
    internal readonly string Host;
    internal readonly int Port;
    internal readonly bool UsesUdp;

    private EmbeddedAmnezia(Dictionary<string, object> outbound, string host, int port, bool usesUdp)
    {
        Outbound = outbound;
        Host = host;
        Port = port;
        UsesUdp = usesUdp;
    }

    internal static string ReadExport(string path)
    {
        byte[] clear;
        using (var file = File.OpenRead(path))
        {
            if (file.Length == 0 || file.Length > MaxProfileSize)
                throw new ProxyFailure("Файл AmneziaWG пуст или слишком велик.");
            using (var reader = new BinaryReader(file)) clear = reader.ReadBytes((int)file.Length);
        }
        try
        {
            return new UTF8Encoding(false, true).GetString(clear).TrimStart('\uFEFF').Trim();
        }
        finally { Array.Clear(clear, 0, clear.Length); }
    }

    internal static string LoadLegacyExport()
    {
        byte[] clear = null;
        try
        {
            clear = ProtectedData.Unprotect(File.ReadAllBytes(ProfilePath), null, DataProtectionScope.CurrentUser);
            return new UTF8Encoding(false, true).GetString(clear).TrimStart('\uFEFF');
        }
        catch (CryptographicException) { throw new ProxyFailure("Windows не открыла защищённый профиль AmneziaWG. Импортируйте его заново."); }
        catch (DecoderFallbackException) { throw InvalidProfile(); }
        finally { if (clear != null) Array.Clear(clear, 0, clear.Length); }
    }

    internal static EmbeddedAmnezia Parse(string text)
    {
        var sections = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> current = null;
        using (var reader = new StringReader(text))
        {
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                line = line.Split('#')[0].Trim();
                if (line.Length == 0) continue;
                if (line.Equals("[Interface]", StringComparison.OrdinalIgnoreCase) || line.Equals("[Peer]", StringComparison.OrdinalIgnoreCase))
                {
                    if (sections.ContainsKey(line)) throw InvalidProfile();
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    sections.Add(line, current);
                    continue;
                }
                int equal = line.IndexOf('=');
                if (current == null || equal < 1) throw InvalidProfile();
                string key = line.Substring(0, equal).Trim();
                if (key.StartsWith("PreUp", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("PostUp", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("PreDown", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("PostDown", StringComparison.OrdinalIgnoreCase) ||
                    current.ContainsKey(key)) throw InvalidProfile();
                current.Add(key, line.Substring(equal + 1).Trim());
            }
        }
        Dictionary<string, string> device, peer;
        if (!sections.TryGetValue("[Interface]", out device) || !sections.TryGetValue("[Peer]", out peer))
            throw InvalidProfile();

        var endpoint = Required(peer, "Endpoint");
        int colon = endpoint.LastIndexOf(':');
        int port;
        if (colon < 1 || !Int32.TryParse(endpoint.Substring(colon + 1), NumberStyles.None,
            CultureInfo.InvariantCulture, out port) || port < 1 || port > 65535) throw InvalidProfile();
        string host = endpoint.Substring(0, colon);
        if (Uri.CheckHostName(host) == UriHostNameType.Unknown || host.Contains(":"))
            throw new ProxyFailure("В этой сборке нужен IPv4-адрес или DNS-имя сервера AmneziaWG.");

        var addresses = Required(device, "Address").Split(',').Select(value => ParseAddress(value, false)).ToArray();
        var ip4 = addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork);
        var ip6 = addresses.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetworkV6);
        if (ip4 == null) throw InvalidProfile();
        var allowed = Required(peer, "AllowedIPs").Split(',').Select(value => value.Trim()).ToArray();
        foreach (string network in allowed) ParseAddress(network, true);

        var options = new Dictionary<string, object> { { "version", 3 }, { "header-protection-key", Key(device, "HeaderProtectionKey") } };
        foreach (string key in new[] { "Jc", "Jmin", "Jmax", "S1", "S2", "S3", "S4" })
        {
            string value;
            if (device.TryGetValue(key, out value)) options.Add(key.ToLowerInvariant(), Integer(value, 65535));
        }
        foreach (string key in new[] { "H1", "H2", "H3", "H4", "I1", "I2", "I3", "I4", "I5" })
        {
            string value;
            if (device.TryGetValue(key, out value) && value.Length != 0) options.Add(key.ToLowerInvariant(), value);
        }
        var ranges = new Dictionary<string, string> {
            { "ContentPaddingAddition", "content-padding-addition" }, { "RekeyAfterTime", "rekey-after-time" },
            { "RekeyTimeout", "rekey-timeout" }, { "RejectAfterTime", "reject-after-time" },
            { "KeepaliveTimeout", "keepalive-timeout" }, { "MaxHandshakeAttempts", "max-handshake-attempts" }
        };
        foreach (var range in ranges)
        {
            string value;
            if (!device.TryGetValue(range.Key, out value)) continue;
            RangeStart(value);
            options.Add(range.Value, value);
        }
        foreach (var flag in new Dictionary<string, string> { { "RandomTrailers", "random-trailers" }, { "DisableCookies", "disable-cookies" } })
        {
            string value;
            if (!device.TryGetValue(flag.Key, out value)) continue;
            value = value.ToLowerInvariant();
            if (!new[] { "0", "1", "off", "on", "no", "yes", "false", "true" }.Contains(value)) throw InvalidProfile();
            options.Add(flag.Value, new[] { "1", "on", "yes", "true" }.Contains(value));
        }
        var remote = new Dictionary<string, object> { { "server", host }, { "port", port },
            { "public-key", Key(peer, "PublicKey") }, { "allowed-ips", allowed } };
        if (peer.ContainsKey("PresharedKey")) remote.Add("pre-shared-key", Key(peer, "PresharedKey"));
        var outbound = new Dictionary<string, object> { { "name", "SG-Amnezia" }, { "type", "wireguard" },
            { "ip", ip4.ToString() }, { "private-key", Key(device, "PrivateKey") }, { "peers", new[] { remote } },
            { "udp", true }, { "workers", 1 }, { "amnezia-wg-option", options } };
        if (ip6 != null) outbound.Add("ipv6", ip6.ToString());
        if (device.ContainsKey("MTU")) outbound.Add("mtu", Integer(device["MTU"], 65535));
        if (peer.ContainsKey("PersistentKeepalive")) outbound.Add("persistent-keepalive", RangeStart(peer["PersistentKeepalive"]));
        return new EmbeddedAmnezia(outbound, host, port, true);
    }

    internal static EmbeddedAmnezia ParseVless(string link)
    {
        Uri uri;
        Guid id;
        if (link == null || link.Length > MaxProfileSize || !Uri.TryCreate(link.Trim(), UriKind.Absolute, out uri) ||
            !uri.Scheme.Equals("vless", StringComparison.OrdinalIgnoreCase) || uri.Port < 1 || uri.Port > 65535 ||
            !Guid.TryParseExact(Uri.UnescapeDataString(uri.UserInfo), "D", out id) || id == Guid.Empty ||
            uri.HostNameType == UriHostNameType.Unknown || uri.HostNameType == UriHostNameType.IPv6 ||
            (uri.AbsolutePath.Length != 0 && uri.AbsolutePath != "/"))
            throw InvalidVless();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string item in uri.Query.TrimStart('?').Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = item.IndexOf('=');
            if (equals < 1) throw InvalidVless();
            string name = Uri.UnescapeDataString(item.Substring(0, equals));
            if (options.ContainsKey(name)) throw InvalidVless();
            options[name] = Uri.UnescapeDataString(item.Substring(equals + 1));
        }
        string transport = VlessOption(options, "type", "tcp");
        string flow = VlessOption(options, "flow");
        string nameForTls = VlessOption(options, "sni");
        string publicKey = VlessOption(options, "pbk");
        string shortId = VlessOption(options, "sid");
        if (VlessOption(options, "security") != "reality" ||
            VlessOption(options, "encryption", "none") != "none" ||
            VlessOption(options, "headerType", "none") != "none" ||
            (transport != "tcp" && transport != "xhttp") ||
            (flow != "" && (flow != "xtls-rprx-vision" || transport != "tcp")) ||
            Uri.CheckHostName(nameForTls) != UriHostNameType.Dns ||
            !System.Text.RegularExpressions.Regex.IsMatch(publicKey, @"\A[A-Za-z0-9_-]{43}\z") ||
            !System.Text.RegularExpressions.Regex.IsMatch(shortId, @"\A(?:[0-9a-fA-F]{2}){0,8}\z"))
            throw InvalidVless();
        string packet = VlessOption(options, "packetEncoding", "xudp");
        if (packet != "xudp" && packet != "packetaddr" && packet != "") throw InvalidVless();
        var outbound = new Dictionary<string, object> {
            { "name", "SG-Amnezia" }, { "type", "vless" }, { "server", uri.IdnHost }, { "port", uri.Port },
            { "uuid", id.ToString("D") }, { "network", transport }, { "tls", true }, { "servername", nameForTls },
            { "client-fingerprint", VlessOption(options, "fp", "chrome") }, { "udp", true },
            { "packet-encoding", packet }, { "reality-opts", new Dictionary<string, string> {
                { "public-key", publicKey }, { "short-id", shortId } } }
        };
        if (flow.Length != 0) outbound.Add("flow", flow);
        if (transport == "xhttp")
        {
            string path = VlessOption(options, "path", "/");
            string mode = VlessOption(options, "mode", "auto");
            if (!path.StartsWith("/", StringComparison.Ordinal) || path.Any(Char.IsControl) ||
                !new[] { "auto", "packet-up", "stream-up", "stream-one" }.Contains(mode) || options.ContainsKey("extra"))
                throw InvalidVless();
            var http = new Dictionary<string, string> { { "path", path }, { "mode", mode } };
            string host = VlessOption(options, "host");
            if (host.Length != 0)
            {
                if (Uri.CheckHostName(host) == UriHostNameType.Unknown) throw InvalidVless();
                http.Add("host", host);
            }
            outbound.Add("xhttp-opts", http);
        }
        return new EmbeddedAmnezia(outbound, uri.IdnHost, uri.Port, false);
    }

    private static string VlessOption(Dictionary<string, string> options, string name, string fallback = "")
    {
        string value;
        return options.TryGetValue(name, out value) ? value : fallback;
    }

    private static ProxyFailure InvalidVless()
    {
        return new ProxyFailure("Нужна ссылка VLESS Reality с транспортом TCP или XHTTP и параметрами сервера.");
    }

    private static IPAddress ParseAddress(string text, bool requirePrefix)
    {
        string[] parts = text.Trim().Split('/');
        IPAddress ip;
        if (parts.Length > 2 || (requirePrefix && parts.Length != 2) || !IPAddress.TryParse(parts[0], out ip))
            throw InvalidProfile();
        if (parts.Length == 2) Integer(parts[1], ip.GetAddressBytes().Length * 8);
        return ip;
    }

    private static string Required(Dictionary<string, string> section, string name)
    {
        string value;
        if (!section.TryGetValue(name, out value) || String.IsNullOrEmpty(value)) throw InvalidProfile();
        return value;
    }

    private static string Key(Dictionary<string, string> section, string name)
    {
        string value = Required(section, name);
        byte[] bytes;
        try { bytes = Convert.FromBase64String(value); }
        catch (FormatException) { throw InvalidProfile(); }
        try
        {
            if (bytes.Length != 32) throw InvalidProfile();
            return Convert.ToBase64String(bytes);
        }
        finally { Array.Clear(bytes, 0, bytes.Length); }
    }

    private static int Integer(string value, int max)
    {
        int number;
        if (!Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 0 || number > max)
            throw InvalidProfile();
        return number;
    }

    private static int RangeStart(string value)
    {
        string[] bounds = value.Split('-');
        if (bounds.Length > 2) throw InvalidProfile();
        int first = Integer(bounds[0], Int32.MaxValue);
        if (bounds.Length == 2 && Integer(bounds[1], Int32.MaxValue) < first) throw InvalidProfile();
        return first;
    }

    private static ProxyFailure InvalidProfile()
    {
        return new ProxyFailure("Нужен корректный файл AmneziaWG 3.1 с одним сервером и HeaderProtectionKey.");
    }

    internal IPAddress ResolvePeer()
    {
        IPAddress literal;
        if (IPAddress.TryParse(Host, out literal)) return literal;
        var ip = Dns.GetHostAddresses(Host).FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork);
        if (ip == null) throw new ProxyFailure("У входного сервера нет IPv4-адреса.");
        return ip;
    }

    internal string MakeConfig(IPAddress peer, string directInterface, int port, NetworkCredential local,
        NetworkCredential iproyal, EmbeddedAmnezia ipv6Profile = null, IPAddress ipv6Peer = null)
    {
        var proxies = new List<Dictionary<string, object>> {
            MakeOutbound(peer, directInterface, "SG-Amnezia"),
            new Dictionary<string, object> {
                { "name", "SG-IPRoyal" }, { "type", "socks5" }, { "server", HttpRelay.UpstreamAddress },
                { "port", SystemTunnel.SocksPort }, { "username", iproyal.UserName }, { "password", iproyal.Password },
                { "udp", true }, { "dialer-proxy", "SG-Amnezia" }
            }
        };
        var rules = new List<string>();
        if (ipv6Profile != null)
        {
            if (ReferenceEquals(ipv6Profile, this))
                rules.Add("IP-CIDR6,::/0,SG-Amnezia,no-resolve");
            else
            {
                proxies.Add(ipv6Profile.MakeOutbound(ipv6Peer, directInterface, "SG-IPv6"));
                rules.Add("IP-CIDR6,::/0,SG-IPv6,no-resolve");
            }
        }
        rules.Add("MATCH,SG-IPRoyal");
        return new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
            { "mode", "rule" }, { "log-level", "silent" }, { "allow-lan", false },
            { "bind-address", "127.0.0.1" }, { "socks-port", port },
            { "authentication", new[] { local.UserName + ":" + local.Password } },
            { "proxies", proxies }, { "rules", rules }
        });
    }

    private Dictionary<string, object> MakeOutbound(IPAddress peer, string directInterface, string name)
    {
        var carrier = new Dictionary<string, object>(Outbound);
        carrier["name"] = name;
        if (UsesUdp)
        {
            var remote = new Dictionary<string, object>(((Dictionary<string, object>[])carrier["peers"])[0]);
            remote["server"] = peer.ToString();
            carrier["peers"] = new[] { remote };
        }
        else carrier["server"] = peer.ToString();
        if (directInterface != null) carrier["interface-name"] = directInterface;
        return carrier;
    }

    internal static Process Launch(BrowserSession job, int socksPort, string config, CancellationToken token)
    {
        string key = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        string home = Path.Combine(ProfileDirectory, "AmneziaWG");
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int apiPort;
            do { apiPort = SystemTunnel.FreePort(0); } while (apiPort == socksPort);
            var process = StartBootstrap(job, apiPort, key, home);
            try
            {
                WaitForPort(process, apiPort, token);
                ApplyConfig(apiPort, key, config, token);
                WaitForPort(process, socksPort, token);
                return process;
            }
            catch (ProxyFailure)
            {
                bool exited = process.HasExited;
                process.Dispose();
                if (!exited || token.IsCancellationRequested || attempt == 2) throw;
            }
            catch { process.Dispose(); throw; }
        }
        throw new ProxyFailure("Встроенное ядро AmneziaWG не открыло локальный порт.");
    }

    internal static Process StartBootstrap(BrowserSession job, int apiPort, string key, string home)
    {
        if (!SystemTunnel.HasHash(EnginePath, EngineHash))
            throw new ProxyFailure("Компонент SGVpnAwg.exe отсутствует или не прошёл проверку.");
        Directory.CreateDirectory(home);
        const string bootstrap = "{\"log-level\":\"silent\",\"allow-lan\":false,\"rules\":[\"MATCH,REJECT\"]}";
        var command = new StringBuilder("\"" + EnginePath + "\" -d \"" + home + "\" -config " +
            Convert.ToBase64String(Encoding.UTF8.GetBytes(bootstrap)) + " -ext-ctl 127.0.0.1:" + apiPort + " -secret " + key);
        return Process.GetProcessById(job.Start(EnginePath, command, true));
    }

    private static void WaitForPort(Process process, int port, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(7))
        {
            token.ThrowIfCancellationRequested();
            if (process.HasExited) break;
            if (SystemTunnel.LocalPortOwner(port, EnginePath) == process.Id) return;
            token.WaitHandle.WaitOne(100);
        }
        throw new ProxyFailure("Встроенное ядро AmneziaWG не открыло локальный порт.");
    }

    internal static void ApplyConfig(int port, string key, string config, CancellationToken token)
    {
        var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/configs?force=true");
        request.Proxy = null;
        request.AllowAutoRedirect = request.KeepAlive = false;
        request.Method = "PUT";
        request.ContentType = "application/json";
        request.Headers[HttpRequestHeader.Authorization] = "Bearer " + key;
        request.Timeout = request.ReadWriteTimeout = 5000;
        byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(new { payload = config }));
        request.ContentLength = data.Length;
        try
        {
            using (token.Register(request.Abort))
            {
                using (var stream = request.GetRequestStream()) stream.Write(data, 0, data.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                    if (response.StatusCode != HttpStatusCode.NoContent)
                        throw new ProxyFailure("Ядро AmneziaWG отклонило конфигурацию.");
            }
        }
        catch (WebException error)
        {
            token.ThrowIfCancellationRequested();
            if (error.Response != null) error.Response.Close();
            throw new ProxyFailure("Ядро AmneziaWG не приняло конфигурацию. Проверьте формат профиля.", error);
        }
        finally { Array.Clear(data, 0, data.Length); }
    }
}
