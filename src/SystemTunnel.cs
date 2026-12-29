using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal sealed class TunnelEndpoint
{
    internal readonly IPAddress Address;
    internal readonly int Port;
    internal readonly bool UsesUdp;

    internal TunnelEndpoint(IPAddress address, int port, bool usesUdp)
    {
        Address = address;
        Port = port;
        UsesUdp = usesUdp;
    }
}

internal sealed class SystemTunnel : IDisposable
{
    internal const string EngineHash = "8F30682EE198855440D2A7FE070D5D3653793B2D01BB8C85EEA88F93BBE7C8B9";
    internal static int SocksPort { get { return Credentials.Profile.SocksPort; } }
    internal const string CheckAddress = "1.1.1.1";
    private const string Ipv6CheckHost = "[2606:4700:4700::1111]";
    private readonly TunRoutes routes = new TunRoutes();
    private readonly BrowserSession job = new BrowserSession();
    private Process engine;
    private Process carrier;
    private TunSessionGuard guard;
    internal int AmneziaPort { get; private set; }
    internal bool Embedded { get; private set; }
    internal bool HasIpv6Exit { get; private set; }
    internal bool Running { get { return engine != null && !engine.HasExited && (!Embedded || carrier != null && !carrier.HasExited); } }
    internal int? EngineExitCode { get { return engine != null && engine.HasExited ? (int?)engine.ExitCode : null; } }
    internal int? CarrierExitCode { get { return carrier != null && carrier.HasExited ? (int?)carrier.ExitCode : null; } }

    internal static bool IsAdministrator()
    {
        using (var identity = WindowsIdentity.GetCurrent())
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    internal static string EnginePath { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "engine", "SGVpnTun.exe"); } }
    private static string AmneziaServicePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "AmneziaVPN", "AmneziaVPN-service.exe"); } }

    internal static bool VerifyEngine(string path)
    {
        return HasHash(path, EngineHash);
    }

    internal static bool HasHash(string path, string hash)
    {
        if (!File.Exists(path)) return false;
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") == hash;
    }

    internal static SystemTunnel Start(NetworkCredential credentials, CancellationToken token, string[] excludedSites, ConnectionLog log,
        EmbeddedAmnezia profile = null, EmbeddedAmnezia ipv6Profile = null)
    {
        if (ipv6Profile != null && profile == null)
            throw new ProxyFailure("Для отдельного выхода IPv6 выберите встроенный туннель.");
        if (ipv6Profile != null && ipv6Profile.UsesUdp && !ipv6Profile.Outbound.ContainsKey("ipv6"))
            throw new ProxyFailure("В выбранном профиле AmneziaWG для IPv6 должен быть адрес IPv6 от сервера.");
        log.Step("Права администратора и компонент SGVpnTun");
        if (!IsAdministrator()) throw new ProxyFailure("Для системного режима нужны права администратора Windows.");
        if (!VerifyEngine(EnginePath)) throw new ProxyFailure("Компонент SGVpnTun.exe отсутствует или не прошёл проверку.");
        TunRoutes.CheckLayout();
        TunSessionGuard.CheckLayout();
        log.Step("Чтение исключений приложений");
        string[] savedApps = AppExclusions.Read(AppExclusions.ListPath);
        string[] apps = savedApps.Where(File.Exists).ToArray();
        log.Record("Прямой доступ для приложений: " + apps.Length + ". Файлов не найдено: " + (savedApps.Length - apps.Length) + ".");
        log.Step("Проверка исходного маршрута Windows");
        EnsureNoCompetingDefault(profile == null);
        var session = new SystemTunnel { Embedded = profile != null, HasIpv6Exit = ipv6Profile != null };
        try
        {
            int service = 0;
            if (!session.Embedded)
            {
                log.Step("Запуск локального прокси Amnezia");
                session.AmneziaPort = AmneziaProxy.Ensure(token);
                log.Record("Amnezia сообщает локальный порт " + session.AmneziaPort + ".");
                log.Step("Ожидание освобождения маршрута Windows");
                WaitForDefaultRoute(token);
                log.Step("Проверка владельца локального прокси Amnezia");
                service = Owner(session.AmneziaPort);
            }
            token.ThrowIfCancellationRequested();
            log.Step("Подготовка адаптера TUN и исключений");
            var directNetwork = InternetInterface("1.1.1.1");
            if (directNetwork == null)
                throw new ProxyFailure("Windows не определила сетевой адаптер для исключений сайтов.");

            IPAddress peer = null;
            TunnelEndpoint ipv6Exit = null;
            NetworkCredential carrierLogin = null;
            if (session.Embedded)
            {
                log.Step(profile.UsesUdp ? "Запуск встроенного AmneziaWG" : "Запуск встроенного VLESS Reality");
                peer = ResolveCarrier(profile, directNetwork, token);
                if (ipv6Profile != null && !ReferenceEquals(profile, ipv6Profile))
                {
                    var address = ResolveCarrier(ipv6Profile, directNetwork, token);
                    if (profile.UsesUdp && ipv6Profile.UsesUdp && peer.Equals(address) && profile.Port == ipv6Profile.Port &&
                        Equals(profile.Outbound["private-key"], ipv6Profile.Outbound["private-key"]))
                        throw new ProxyFailure("Профили используют один ключ AmneziaWG на одном сервере. " +
                            "Выберите один и тот же профиль для обоих маршрутов или используйте отдельный ключ для IPv6.");
                    ipv6Exit = new TunnelEndpoint(address, ipv6Profile.Port, ipv6Profile.UsesUdp);
                }
                session.AmneziaPort = FreePort(0);
                carrierLogin = new NetworkCredential("sg", Guid.NewGuid().ToString("N"));
                string carrierConfig = profile.MakeConfig(peer, directNetwork.Name, session.AmneziaPort, carrierLogin,
                    credentials, ipv6Profile, ipv6Exit == null ? null : ipv6Exit.Address);
                session.carrier = EmbeddedAmnezia.Launch(session.job, session.AmneziaPort, carrierConfig, token);
            }

            int mixedPort = FreePort();
            string adapterName = "SG VPN TUN " + Guid.NewGuid().ToString("N").Substring(0, 8);
            session.engine = Launch(session.job, EnginePath, "run",
                Config(credentials, session.AmneziaPort, mixedPort, adapterName, excludedSites,
                    directNetwork.Name, SiteExclusions.CachePath, carrierLogin, ipv4Only: !session.HasIpv6Exit, apps: apps), token);
            session.WaitFor(mixedPort, adapterName, token);
            log.Step("Проверка TCP и внешнего IP через Amnezia и IPRoyal");
            log.Record("Маршрут проверки: SGVpnTun 127.0.0.1:" + mixedPort + ", Amnezia 127.0.0.1:" +
                session.AmneziaPort + ", IPRoyal SOCKS5 порт " + SocksPort + ".");
            try
            {
                ConfirmExit(CheckExit("http://127.0.0.1:" + mixedPort, token, log).GetAwaiter().GetResult(), log);
            }
            catch (ProxyFailure error)
            {
                if (!session.Embedded && error.InnerException != null && !token.IsCancellationRequested)
                    DiagnoseStartupChain(session.AmneziaPort, IPAddress.Parse(HttpRelay.UpstreamAddress), SocksPort,
                        credentials, log, token, service);
                throw;
            }
            log.Step("Проверка UDP через Amnezia и IPRoyal");
            ConfirmStartupUdp(mixedPort, token);
            IPAddress[] peers = session.Embedded ? new[] { peer } : CarrierPeers(service);
            log.Step("Настройка сетевого адаптера SG VPN");
            var adapter = FindAdapter(adapterName);
            if (adapter == null) throw new ProxyFailure("Адаптер SG VPN исчез до установки маршрутов.");
            var properties = adapter.GetIPProperties();
            int i4 = properties.GetIPv4Properties().Index, i6 = properties.GetIPv6Properties().Index;
            token.ThrowIfCancellationRequested();
            SetTunMetric(adapterName, i4, i6, token);
            var directProperties = directNetwork.GetIPProperties();
            int direct4 = directProperties.GetIPv4Properties().Index;
            int direct6 = !directNetwork.Supports(NetworkInterfaceComponent.IPv6) ? 0 :
                directProperties.GetIPv6Properties().Index;
            log.Step("Включение Kill Switch");
            session.guard = new TunSessionGuard(i4, i6, session.Embedded ? EmbeddedAmnezia.EnginePath : AmneziaServicePath,
                EnginePath, session.AmneziaPort, peers, direct4, direct6, session.Embedded ? profile.Port : 0,
                session.Embedded && profile.UsesUdp, ipv6Exit, apps.Length > 0);
            log.Step("Установка маршрутов Windows");
            session.routes.Install(i4, i6, ipv6Exit == null ? peers : peers.Concat(new[] { ipv6Exit.Address }).Distinct());
            log.Step("Проверка системного выхода TCP через Сингапур");
            ConfirmExit(CheckExit(null, token, log).GetAwaiter().GetResult(), log);
            log.Step("Проверка системного выхода UDP через Сингапур");
            ConfirmRoutedUdp(token);
            if (session.HasIpv6Exit)
            {
                log.Step("Проверка системного выхода IPv6 через Сингапур");
                var result = CheckExit(null, token, log, ipv6: true).GetAwaiter().GetResult();
                IPAddress address;
                if (result == null || !IPAddress.TryParse(result.Address, out address) ||
                    address.AddressFamily != AddressFamily.InterNetworkV6 || address.IsIPv4MappedToIPv6)
                    throw new ProxyFailure("Cloudflare не подтвердил внешний адрес IPv6.");
                if (result.Country != "SG")
                    throw new ProxyFailure("Cloudflare не подтвердил выход IPv6 через Сингапур.");
                log.Record("Выход IPv6 через Сингапур подтверждён.");
            }
            token.ThrowIfCancellationRequested();
            return session;
        }
        catch
        {
            session.Dispose();
            log.Record("Незавершённое подключение очищено, Kill Switch SG VPN выключен.");
            throw;
        }
    }

    private static IPAddress ResolveCarrier(EmbeddedAmnezia profile, NetworkInterface directNetwork, CancellationToken token)
    {
        var peer = profile.ResolvePeer();
        token.ThrowIfCancellationRequested();
        var carrierNetwork = InternetInterface(peer.ToString());
        if (carrierNetwork == null || carrierNetwork.Id != directNetwork.Id)
            throw new ProxyFailure("До сервера туннеля нужен прямой маршрут через основной сетевой адаптер.");
        return peer;
    }

    private static void SetTunMetric(string adapterName, int index4, int index6, CancellationToken token)
    {
        string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var executable = Path.Combine(system, @"WindowsPowerShell\v1.0\powershell.exe");
        string command = "$ErrorActionPreference='Stop'; foreach ($pair in @(@('IPv4'," + index4 + "),@('IPv6'," + index6 + "))) { " +
            "$item=Get-NetIPInterface -InterfaceIndex $pair[1] -AddressFamily $pair[0] -PolicyStore ActiveStore; " +
            "if ($item.InterfaceAlias -ne '" + adapterName + "') { exit 1 }; " +
            "Set-NetIPInterface -InterfaceIndex $pair[1] -AddressFamily $pair[0] -PolicyStore ActiveStore -AutomaticMetric Disabled -InterfaceMetric 3 }";
        var start = new ProcessStartInfo(executable, "-NoProfile -NonInteractive -Command \"" + command + "\"") {
            UseShellExecute = false, CreateNoWindow = true
        };
        using (var process = Process.Start(start))
        {
            var time = Stopwatch.StartNew();
            try
            {
                while (!process.WaitForExit(200))
                {
                    token.ThrowIfCancellationRequested();
                    if (time.Elapsed.TotalSeconds > 12) throw new ProxyFailure("Windows не ответила на настройку адаптера SG VPN.");
                }
                if (process.ExitCode != 0) throw new ProxyFailure("Не удалось настроить приоритет адаптера SG VPN.");
            }
            finally { if (!process.HasExited) process.Kill(); }
        }
    }

    internal static string Config(NetworkCredential credential, int amneziaPort, int checkPort, string adapter,
        string[] excludedSites = null, string directInterface = null, string siteCache = null,
        NetworkCredential carrierLogin = null, bool ipv4Only = false, string[] apps = null)
    {
        var inbounds = new List<object>();
        if (checkPort != 0)
            inbounds.Add(new { type = "mixed", tag = "sg-probe", listen = "127.0.0.1", listen_port = checkPort });
        if (adapter != null)
            inbounds.Add(new
            {
                type = "tun", tag = "sg-system", interface_name = adapter,
                address = new[] { TunRoutes.Address4 + "/30", TunRoutes.Address6 + "/126" },
                dns_mode = "native", dns_address = new[] { TunRoutes.Gateway4, TunRoutes.Gateway6 },
                auto_route = false, strict_route = false, mtu = 1380, stack = "gvisor"
            });
        var dnsServers = new List<object> { new { type = "https", tag = "sg-dns", server = "1.1.1.1", detour = "sg" } };
        var dnsRules = new List<object>();
        string[] ipv6AddressQueries = { "AAAA", "HTTPS", "SVCB" };
        var routeRules = new List<object> { new { inbound = "sg-system", port = 53,
            ip_cidr = new[] { TunRoutes.Gateway4 + "/32", TunRoutes.Gateway6 + "/128" }, action = "hijack-dns" } };
        var outbounds = new List<object>();
        if (carrierLogin != null)
            outbounds.Add(new { type = "socks", tag = "sg", version = "5", server = "127.0.0.1", server_port = amneziaPort,
                username = carrierLogin.UserName, password = carrierLogin.Password });
        else
        {
            outbounds.Add(new { type = "socks", tag = "sg", version = "5", server = HttpRelay.UpstreamAddress, server_port = SocksPort,
                username = credential.UserName, password = credential.Password, detour = "amnezia" });
            outbounds.Add(new { type = "socks", tag = "amnezia", version = "5", server = "127.0.0.1", server_port = amneziaPort });
        }
        if (siteCache != null || directInterface != null)
        {
            // Keep IPs distinct even when two sites share the same public server.
            dnsServers.Add(new { type = "fakeip", tag = "sg-site-address", inet4_range = "198.19.0.0/16", inet6_range = "2001:2:5347::/64" });
        }
        if (directInterface != null)
        {
            var internalAddresses = SiteExclusions.InternalAddresses(excludedSites);
            string[] domains = excludedSites.Where(entry => !SiteExclusions.IsAddressRange(entry) && !entry.Contains("=")).ToArray();
            string[] addresses = excludedSites.Where(SiteExclusions.IsAddressRange).ToArray();
            string[] suffixes = new[] { SiteExclusions.DirectDomainSuffix }.Concat(
                domains.Select(domain => "." + domain)).ToArray();
            string[] siteInbounds = { "sg-system", "sg-probe" };
            if (ipv4Only)
                dnsRules.Add(new { domain = HttpRelay.CheckHost, query_type = ipv6AddressQueries, action = "predefined", rcode = "NOERROR" });
            dnsRules.Add(new { domain = HttpRelay.CheckHost, action = "route", server = "sg-dns" });
            if (internalAddresses.Count != 0)
            {
                string[] names = internalAddresses.Keys.ToArray();
                dnsRules.Add(new { domain = names, query_type = new[] { "A", "AAAA" },
                    action = "route", server = "sg-site-address", rewrite_ttl = 5 });
                dnsRules.Add(new { domain = names, query_type = new[] { "HTTPS", "SVCB" },
                    action = "predefined", rcode = "NOERROR" });
            }
            dnsRules.Add(new { domain = domains, domain_suffix = suffixes, query_type = new[] { "A", "AAAA" },
                action = "route", server = "sg-site-address", rewrite_ttl = 5 });
            if (ipv4Only)
                dnsRules.Add(new { domain = domains, domain_suffix = suffixes, query_type = new[] { "HTTPS", "SVCB" },
                    action = "route", server = "sg-dns" });
            routeRules.Add(new { inbound = siteInbounds, domain = HttpRelay.CheckHost, action = "route", outbound = "sg" });
            foreach (var entry in internalAddresses)
                routeRules.Add(new { inbound = siteInbounds, domain = entry.Key, port = SiteExclusions.WebPorts,
                    action = "route", outbound = "sg-direct", override_address = entry.Value.ToString() });
            // Only traffic captured by TUN. Keep DNS/DoT and the local probe on their normal routes.
            if (apps != null && apps.Length > 0)
            {
                // sing-box compares process_path case-sensitively even on Windows.
                var exactPaths = apps.Select(path => "(?i)^" + System.Text.RegularExpressions.Regex.Escape(path) + "$").ToArray();
                routeRules.Add(new { inbound = "sg-system", process_path_regex = exactPaths, network = new[] { "tcp", "udp" },
                    port_range = new[] { "1:52", "54:852", "854:65535" }, action = "route", outbound = "sg-direct" });
            }
            routeRules.Add(new { inbound = siteInbounds, domain = domains, domain_suffix = suffixes, port = SiteExclusions.WebPorts,
                action = "route", outbound = "sg-direct" });
            if (addresses.Length != 0)
            {
                routeRules.Add(new { inbound = siteInbounds, ip_cidr = new[] { CheckAddress + "/32" },
                    action = "route", outbound = "sg" });
                routeRules.Add(new { inbound = siteInbounds, ip_cidr = addresses, port = SiteExclusions.WebPorts,
                    action = "route", outbound = "sg-direct" });
            }
            outbounds.Add(new { type = "direct", tag = "sg-direct", bind_interface = directInterface,
                domain_resolver = new { server = "sg-dns", strategy = "prefer_ipv4" } });
        }
        if (ipv4Only)
        {
            // HTTPS and SVCB may carry IPv6 address hints even when the AAAA answer is empty.
            dnsRules.Add(new { query_type = ipv6AddressQueries, action = "predefined", rcode = "NOERROR" });
            // Cached addresses and encrypted DNS can bypass the DNS rules. Reject before the SOCKS outbound.
            routeRules.Add(new { ip_version = 6, action = "reject", no_drop = true });
        }
        var config = new Dictionary<string, object> {
            { "log", new { disabled = true } }, { "inbounds", inbounds },
            { "dns", new { servers = dnsServers, rules = dnsRules, final = "sg-dns" } },
            { "route", new { rules = routeRules, final = "sg" } }, { "outbounds", outbounds }
        };
        if (siteCache != null) config.Add("experimental", new { cache_file = new { enabled = true, path = siteCache, store_fakeip = true } });
        return new JavaScriptSerializer().Serialize(config);
    }

    internal static Process Launch(BrowserSession job, string executable, string command, string config, CancellationToken token)
    {
        string name = "SGVpn-config-" + Guid.NewGuid().ToString("N");
        var security = new PipeSecurity();
        using (var identity = WindowsIdentity.GetCurrent())
            security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.FullControl, AccessControlType.Allow));
        using (var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 4096, 4096, security))
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (timeout.Token.Register(pipe.Dispose))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            var process = Process.GetProcessById(job.Start(executable,
                new StringBuilder("\"" + executable + "\" " + command + " -c \"\\\\.\\pipe\\" + name + "\""), true));
            byte[] bytes = Encoding.UTF8.GetBytes(config);
            try
            {
                if (process.Handle == IntPtr.Zero) throw new IOException("SGVpnTun did not start.");
                pipe.WaitForConnectionAsync(timeout.Token).GetAwaiter().GetResult();
                pipe.WriteAsync(bytes, 0, bytes.Length, timeout.Token).GetAwaiter().GetResult();
                pipe.WaitForPipeDrain();
                return process;
            }
            catch
            {
                process.Dispose();
                throw;
            }
            finally { Array.Clear(bytes, 0, bytes.Length); }
        }
    }

    private static void WaitForDefaultRoute(CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { EnsureNoCompetingDefault(false); return; }
            catch (ProxyFailure)
            {
                if (clock.Elapsed.TotalSeconds >= 8) throw;
            }
            token.WaitHandle.WaitOne(250);
        }
    }

    private static void EnsureNoCompetingDefault(bool allowAmnezia)
    {
        foreach (string address in new[] { "1.1.1.1", "208.67.222.222" })
        {
            var network = InternetInterface(address);
            if (network != null && String.Equals(network.Name, "AmneziaVPN", StringComparison.OrdinalIgnoreCase))
            {
                if (allowAmnezia) continue;
                throw new ProxyFailure("Системный VPN Amnezia удерживает маршрут по умолчанию. Отключите VPN в Amnezia и повторите подключение SG VPN.");
            }
            if (network != null && (network.NetworkInterfaceType == NetworkInterfaceType.Tunnel ||
                network.NetworkInterfaceType == NetworkInterfaceType.Ppp || network.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                network.Name.IndexOf("VPN", StringComparison.OrdinalIgnoreCase) >= 0 ||
                network.Description.IndexOf("WireGuard", StringComparison.OrdinalIgnoreCase) >= 0))
                throw new ProxyFailure("Системный VPN всё ещё держит маршрут по умолчанию. SG VPN остановил запуск.");
        }
    }

    private static NetworkInterface InternetInterface(string address)
    {
        uint index;
        if (GetBestInterface(BitConverter.ToUInt32(IPAddress.Parse(address).GetAddressBytes(), 0), out index) != 0)
            throw new ProxyFailure("У Windows нет маршрута к интернету.");
        return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Supports(NetworkInterfaceComponent.IPv4) &&
            n.GetIPProperties().GetIPv4Properties().Index == index);
    }

    private void WaitFor(int port, string adapter, CancellationToken token)
    {
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(9))
        {
            token.ThrowIfCancellationRequested();
            if (!Running) break;
            if (FindAdapter(adapter) != null && TcpRows(false).Any(row => row.State == 2 && row.Pid == engine.Id && row.Port == port))
                return;
            token.WaitHandle.WaitOne(150);
        }
        int? exitCode = EngineExitCode;
        if (exitCode.HasValue)
            throw new ProxyFailure("Компонент SGVpnTun завершился с кодом " + exitCode.Value + " при запуске адаптера.");
        throw new ProxyFailure("Системный адаптер SG VPN не запустился. Проверьте права и доступность Wintun.");
    }

    private static NetworkInterface FindAdapter(string name)
    {
        return NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == name &&
            n.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == TunRoutes.Address4) &&
            n.GetIPProperties().UnicastAddresses.Any(a => a.Address.ToString() == TunRoutes.Address6));
    }

    internal static async Task<ExitInfo> CheckExit(string proxy, CancellationToken token, ConnectionLog log = null,
        bool ipv6 = false)
    {
        var clock = Stopwatch.StartNew();
        string phase = "ожидание HTTPS-ответа";
        string host = ipv6 ? Ipv6CheckHost : CheckAddress;
        if (log != null) log.Record("HTTPS-проверка Cloudflare " + host + ":443, тайм-аут 10 с.");
        var request = (HttpWebRequest)WebRequest.Create("https://" + host + "/cdn-cgi/trace?sg=" + Guid.NewGuid().ToString("N"));
        request.Proxy = proxy == null ? null : new WebProxy(proxy);
        request.AllowAutoRedirect = request.KeepAlive = false;
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (timeout.Token.Register(request.Abort))
        {
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try
            {
                using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    if (log != null) log.Record("Cloudflare ответил HTTP " + (int)response.StatusCode + " за " +
                        clock.ElapsedMilliseconds + " мс.");
                    phase = "чтение ответа Cloudflare";
                    string ip = null, country = null;
                    for (int i = 0; i < 40; i++)
                    {
                        string line = await reader.ReadLineAsync().ConfigureAwait(false);
                        if (line == null) break;
                        if (line.StartsWith("ip=")) ip = line.Substring(3);
                        if (line.StartsWith("loc=")) country = line.Substring(4);
                    }
                    IPAddress address;
                    return IPAddress.TryParse(ip, out address) ? new ExitInfo(address.ToString(), country) : null;
                }
            }
            catch (Exception error)
            {
                if (!(error is WebException || error is IOException)) throw;
                token.ThrowIfCancellationRequested();
                if (log != null) log.Record("HTTPS-проверка: " + phase + ", прошло " + clock.ElapsedMilliseconds +
                    " мс" + (timeout.IsCancellationRequested ? ", истёк тайм-аут." : "."));
                if (ipv6) throw new ProxyFailure(timeout.IsCancellationRequested ?
                    "Истекло время проверки выхода IPv6. Проверьте профиль и доступность IPv6 на сервере." :
                    "Не удалось проверить выход IPv6. Проверьте профиль и доступность IPv6 на сервере.", error);
                throw new ProxyFailure(timeout.IsCancellationRequested ?
                    "Истекло время проверки внешнего IP через Amnezia и IPRoyal." :
                    "Не удалось проверить внешний IP по цепочке через Amnezia и IPRoyal.", error);
            }
        }
    }

    internal static void ConfirmExit(ExitInfo info, ConnectionLog log = null)
    {
        string reason;
        if (info == null) reason = "Ответ Cloudflare не содержит корректного внешнего IP.";
        else if (info.Address != HttpRelay.UpstreamAddress) reason = "Внешний IP не совпал с адресом IPRoyal из настроек.";
        else if (info.Country != "SG") reason = String.IsNullOrEmpty(info.Country) ?
            "Cloudflare не вернул страну выхода." : "Cloudflare не подтвердил страну выхода Сингапур.";
        else return;
        if (log != null) log.Record(reason);
        throw new ProxyFailure(reason);
    }

    internal static void DiagnoseStartupChain(int amneziaPort, IPAddress upstream, int socksPort,
        NetworkCredential credentials, ConnectionLog log, CancellationToken token, int service = 0)
    {
        var clock = Stopwatch.StartNew();
        string stage = "TCP до локального прокси Amnezia";
        using (var socket = new TcpClient(AddressFamily.InterNetwork))
        using (var limit = CancellationTokenSource.CreateLinkedTokenSource(token))
        using (limit.Token.Register(socket.Close))
        {
            limit.CancelAfter(TimeSpan.FromSeconds(6));
            log.Record("Дополнительная диагностика через Amnezia: лимит 6 с.");
            try
            {
                limit.Token.ThrowIfCancellationRequested();
                if (service != 0 && LocalPortOwner(amneziaPort, AmneziaServicePath) != service)
                    throw new ProxyFailure("Порт больше не принадлежит проверенному процессу AmneziaVPN.");
                socket.Connect(IPAddress.Loopback, amneziaPort);
                var stream = socket.GetStream();
                log.Record(stage + ": соединение установлено.");
                stage = "Приветствие SOCKS5 Amnezia";
                ProbeSocksReply(stream, new byte[] { 5, 1, 0 }, 5, 0);
                stage = "SOCKS5 CONNECT от Amnezia до IPRoyal";
                ProbeSocksConnect(stream, upstream, socksPort);
                log.Record(stage + ": туннель открыт.");
                stage = "Выбор метода авторизации SOCKS5 IPRoyal";
                ProbeSocksReply(stream, new byte[] { 5, 1, 2 }, 5, 2);
                stage = "Авторизация SOCKS5 IPRoyal";
                ProbeSocksAuth(stream, credentials);
                log.Record(stage + ": принята.");
                stage = "SOCKS5 CONNECT от IPRoyal до Cloudflare";
                ProbeSocksConnect(stream, IPAddress.Parse(CheckAddress), 443);
                log.Record(stage + ": туннель открыт.");
                stage = "TLS до Cloudflare";
                using (var tls = new SslStream(stream, true))
                {
                    tls.AuthenticateAsClient(CheckAddress, null, SslProtocols.Tls12, false);
                    log.Record(stage + ": согласован.");
                    stage = "HTTPS-ответ Cloudflare";
                    Write(tls, Encoding.ASCII.GetBytes("GET /cdn-cgi/trace HTTP/1.1\r\nHost: " + CheckAddress +
                        "\r\nConnection: close\r\n\r\n"));
                    var status = Read(tls, 12);
                    int code;
                    if (Encoding.ASCII.GetString(status, 0, 7) != "HTTP/1." ||
                        !Int32.TryParse(Encoding.ASCII.GetString(status, 9, 3), out code) || code < 100 || code > 599)
                        throw new ProxyFailure("Cloudflare вернул некорректную строку статуса HTTP.");
                    log.Record(stage + ": HTTP " + code + " за " + clock.ElapsedMilliseconds + " мс.");
                }
            }
            catch (Exception error)
            {
                if (!token.IsCancellationRequested)
                    log.Fail("Диагностика — " + stage + ", " + clock.ElapsedMilliseconds + " мс. " +
                        (limit.IsCancellationRequested ? "Истёк общий тайм-аут диагностики." :
                            error is ProxyFailure ? error.Message :
                            error is EndOfStreamException ? "Соединение закрылось до получения полного ответа." :
                            error is AuthenticationException ? "Не удалось согласовать защищённое соединение TLS." :
                            "Этап завершился ошибкой."), error);
            }
        }
    }

    private static void ProbeSocksReply(Stream stream, byte[] request, byte version, byte expected)
    {
        Write(stream, request);
        var reply = Read(stream, 2);
        if (reply[0] != version) throw new ProxyFailure("Некорректная версия ответа SOCKS.");
        if (reply[1] != expected) throw new ProxyFailure("Код ответа SOCKS 0x" + reply[1].ToString("X2") +
            ", ожидался 0x" + expected.ToString("X2") + ".");
    }

    private static void ProbeSocksConnect(Stream stream, IPAddress address, int port)
    {
        Write(stream, new byte[] { 5, 1, 0, 1 }.Concat(address.GetAddressBytes())
            .Concat(new[] { (byte)(port >> 8), (byte)port }).ToArray());
        var reply = Read(stream, 4);
        if (reply[0] != 5) throw new ProxyFailure("Некорректная версия ответа SOCKS5.");
        if (reply[1] != 0) throw new ProxyFailure("SOCKS5 CONNECT отклонён, код 0x" + reply[1].ToString("X2") + ".");
        int addressBytes;
        switch (reply[3])
        {
            case 1: addressBytes = 4; break;
            case 3: addressBytes = Read(stream, 1)[0]; break;
            case 4: addressBytes = 16; break;
            default: throw new ProxyFailure("Некорректный тип адреса в ответе SOCKS5.");
        }
        Read(stream, addressBytes + 2);
    }

    private static void ProbeSocksAuth(Stream stream, NetworkCredential credentials)
    {
        var user = Encoding.UTF8.GetBytes(credentials.UserName);
        var password = Encoding.UTF8.GetBytes(credentials.Password);
        byte[] packet = null;
        try
        {
            if (user.Length == 0 || user.Length > 255 || password.Length == 0 || password.Length > 255)
                throw new ProxyFailure("Длина учётных данных не подходит для авторизации SOCKS5.");
            packet = new byte[3 + user.Length + password.Length];
            packet[0] = 1;
            packet[1] = (byte)user.Length;
            Buffer.BlockCopy(user, 0, packet, 2, user.Length);
            packet[2 + user.Length] = (byte)password.Length;
            Buffer.BlockCopy(password, 0, packet, 3 + user.Length, password.Length);
            ProbeSocksReply(stream, packet, 1, 0);
        }
        finally
        {
            Array.Clear(user, 0, user.Length);
            Array.Clear(password, 0, password.Length);
            if (packet != null) Array.Clear(packet, 0, packet.Length);
        }
    }

    private static void ConfirmStartupUdp(int port, CancellationToken token)
    {
        try
        {
            using (var tcp = new TcpClient())
            using (var udp = new UdpClient(0))
            using (token.Register(tcp.Close))
            using (token.Register(udp.Close))
            {
                tcp.Connect(IPAddress.Loopback, port);
                tcp.ReceiveTimeout = tcp.SendTimeout = udp.Client.ReceiveTimeout = 5200;
                var wire = tcp.GetStream();
                Write(wire, new byte[] { 5, 1, 0 });
                if (!Read(wire, 2).SequenceEqual(new byte[] { 5, 0 })) throw new IOException();
                var endpoint = (IPEndPoint)udp.Client.LocalEndPoint;
                Write(wire, new byte[] { 5, 3, 0, 1, 0, 0, 0, 0, (byte)(endpoint.Port >> 8), (byte)endpoint.Port });
                var header = Read(wire, 4);
                if (!header.SequenceEqual(new byte[] { 5, 0, 0, 1 })) throw new IOException();
                var reply = Read(wire, 6);
                udp.Connect(IPAddress.Loopback, reply[4] * 256 + reply[5]);
                byte[] query = new byte[] { 0, 0, 0, 1, 208, 67, 222, 222, 0, 53 }.Concat(IpQuery()).ToArray();
                udp.Send(query, query.Length);
                var sender = new IPEndPoint(IPAddress.Any, 0);
                byte[] packet = udp.Receive(ref sender);
                if (packet.Length < 22 || !packet.Take(10).SequenceEqual(query.Take(10)) ||
                    !IpAnswer(packet.Skip(10).ToArray(), IPAddress.Parse(HttpRelay.UpstreamAddress)))
                    throw new IOException();
            }
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is SocketException || error is ObjectDisposedException)) throw;
            token.ThrowIfCancellationRequested();
            throw new ProxyFailure("UDP через Amnezia и IPRoyal не подтверждён. Системные маршруты не включены.", error);
        }
    }

    private static IPAddress[] CarrierPeers(int service)
    {
        var peers = TcpRows(false).Concat(TcpRows(true)).Where(r => r.State == 5 && r.Pid == service &&
            !IPAddress.IsLoopback(r.Remote) && !r.Remote.Equals(IPAddress.Any) && !r.Remote.Equals(IPAddress.IPv6Any))
            .Select(r => r.Remote).Distinct().ToArray();
        if (peers.Length == 0) throw new ProxyFailure("Не удалось определить адрес соединения Amnezia для маршрутизации TUN.");
        return peers;
    }

    private static void ConfirmRoutedUdp(CancellationToken token)
    {
        try
        {
            using (var udp = new UdpClient())
            using (token.Register(udp.Close))
            {
                udp.Connect("208.67.222.222", 53);
                udp.Client.ReceiveTimeout = 5500;
                byte[] query = IpQuery();
                udp.Send(query, query.Length);
                var reply = new IPEndPoint(IPAddress.Any, 0);
                if (!IpAnswer(udp.Receive(ref reply), IPAddress.Parse(HttpRelay.UpstreamAddress))) throw new IOException();
            }
        }
        catch (Exception error)
        {
            if (!(error is IOException || error is SocketException || error is ObjectDisposedException)) throw;
            token.ThrowIfCancellationRequested();
            throw new ProxyFailure("UDP из обычного приложения Windows не подтвердил выход через Сингапур.", error);
        }
    }

    internal static byte[] IpQuery()
    {
        return new byte[] { 0x51, 0xf1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0,
            4, 109, 121, 105, 112, 7, 111, 112, 101, 110, 100, 110, 115, 3, 99, 111, 109, 0, 0, 1, 0, 1 };
    }

    internal static bool IpAnswer(byte[] data, IPAddress expected)
    {
        if (data.Length < 12 || data[0] != 0x51 || data[1] != 0xf1 || (data[2] & 0x80) == 0 ||
            (data[3] & 0x0f) != 0 || data[4] != 0 || data[5] != 1) return false;
        int offset = NameEnd(data, 12) + 4;
        int count = data[6] * 256 + data[7];
        for (int i = 0; i < count && offset <= data.Length - 10; i++)
        {
            offset = NameEnd(data, offset);
            if (offset > data.Length - 10) return false;
            int size = data[offset + 8] * 256 + data[offset + 9];
            if (offset + 10 + size > data.Length) return false;
            if (data[offset] == 0 && data[offset + 1] == 1 && data[offset + 2] == 0 && data[offset + 3] == 1 &&
                size == 4 && data.Skip(offset + 10).Take(4).SequenceEqual(expected.GetAddressBytes()))
                return true;
            offset += 10 + size;
        }
        return false;
    }

    private static int NameEnd(byte[] data, int offset)
    {
        while (offset < data.Length)
        {
            int length = data[offset++];
            if (length == 0) return offset;
            if ((length & 0xc0) == 0xc0) return offset + 1;
            if (length > 63) break;
            offset += length;
        }
        return data.Length;
    }

    private static int Owner(int port)
    {
        int pid = LocalPortOwner(port, AmneziaServicePath);
        if (pid != 0) return pid;
        throw new ProxyFailure("Порт локального прокси не принадлежит установленной службе AmneziaVPN.");
    }

    internal static int LocalPortOwner(int port, string executable)
    {
        var row = TcpRows(false).FirstOrDefault(r => r.State == 2 && r.Port == port && r.Local.Equals(IPAddress.Loopback));
        if (row != null)
        {
            try
            {
                using (var process = Process.GetProcessById(row.Pid))
                    if (String.Equals(process.MainModule.FileName, executable, StringComparison.OrdinalIgnoreCase)) return row.Pid;
            }
            catch (ArgumentException) { }
            catch (Win32Exception) { }
            catch (InvalidOperationException) { }
        }
        return 0;
    }

    internal static int FreePort(int preferred = 18792)
    {
        if (preferred != 0)
        {
            var preferredSocket = new TcpListener(IPAddress.Loopback, preferred);
            try { preferredSocket.Start(); return ((IPEndPoint)preferredSocket.LocalEndpoint).Port; }
            catch (SocketException) { }
            finally { preferredSocket.Stop(); }
        }
        var fallbackSocket = new TcpListener(IPAddress.Loopback, 0);
        try { fallbackSocket.Start(); return ((IPEndPoint)fallbackSocket.LocalEndpoint).Port; }
        finally { fallbackSocket.Stop(); }
    }

    private static byte[] Read(Stream stream, int length)
    {
        var bytes = new byte[length];
        for (int offset = 0; offset < length;)
        {
            int count = stream.Read(bytes, offset, length - offset);
            if (count == 0) throw new EndOfStreamException();
            offset += count;
        }
        return bytes;
    }
    private static void Write(Stream stream, byte[] bytes) { stream.Write(bytes, 0, bytes.Length); }

    public void Dispose()
    {
        routes.Dispose();
        job.Dispose();
        if (engine != null) { engine.Dispose(); engine = null; }
        if (carrier != null) { carrier.Dispose(); carrier = null; }
        if (guard != null) { guard.Dispose(); guard = null; }
    }

    private sealed class TcpRow
    {
        internal int State, Pid, Port;
        internal IPAddress Local, Remote;
    }

    private static IEnumerable<TcpRow> TcpRows(bool v6)
    {
        int size = 0, family = v6 ? 23 : 2;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 5, 0);
        for (int attempt = 0; attempt < 3 && size >= 4; attempt++)
        {
            IntPtr data = Marshal.AllocHGlobal(size);
            try
            {
                uint result = GetExtendedTcpTable(data, ref size, false, family, 5, 0);
                if (result == 122) continue;
                if (result != 0) throw new Win32Exception((int)result);
                int count = Marshal.ReadInt32(data), stride = v6 ? 56 : 24;
                for (int i = 0; i < count; i++)
                {
                    IntPtr row = IntPtr.Add(data, 4 + i * stride);
                    byte[] local = new byte[v6 ? 16 : 4], remote = new byte[local.Length];
                    Marshal.Copy(IntPtr.Add(row, v6 ? 0 : 4), local, 0, local.Length);
                    Marshal.Copy(IntPtr.Add(row, v6 ? 24 : 12), remote, 0, remote.Length);
                    int port = v6 ? 20 : 8;
                    yield return new TcpRow { Local = new IPAddress(local), Remote = new IPAddress(remote),
                        State = Marshal.ReadInt32(row, v6 ? 48 : 0), Pid = Marshal.ReadInt32(row, v6 ? 52 : 20),
                        Port = Marshal.ReadByte(row, port) * 256 + Marshal.ReadByte(row, port + 1) };
                }
                yield break;
            }
            finally { Marshal.FreeHGlobal(data); }
        }
        throw new IOException("Unable to read the Windows TCP table.");
    }
    [DllImport("iphlpapi.dll")] private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool order, int family, int kind, uint reserved);
    [DllImport("iphlpapi.dll")] private static extern uint GetBestInterface(uint address, out uint index);
}
