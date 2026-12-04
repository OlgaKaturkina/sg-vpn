using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

internal static class SiteExclusions
{
    private const int MaxSites = 128;
    internal const int MaxTextLength = 32768;
    internal const string DirectDomainSuffix = ".ru";
    internal static readonly int[] WebPorts = { 80, 443 };
    private static readonly string DirectoryPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SG VPN Public");
    private static readonly string ListPath = Path.Combine(DirectoryPath, "SiteExclusions.txt");
    internal static readonly string CachePath = Path.Combine(DirectoryPath, "SiteAddresses.db");

    internal static string ReadText()
    {
        if (!File.Exists(ListPath)) return "";
        if (new FileInfo(ListPath).Length > MaxTextLength * 4L) throw new IOException("Site list is too large.");
        return File.ReadAllText(ListPath, Encoding.UTF8);
    }

    internal static void Save(string[] domains)
    {
        Directory.CreateDirectory(DirectoryPath);
        string temp = ListPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllLines(temp, domains, new UTF8Encoding(false));
            if (File.Exists(ListPath)) File.Replace(temp, ListPath, null);
            else File.Move(temp, ListPath);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static string[] Parse(string text)
    {
        if (text.Length > MaxTextLength) throw new ProxyFailure("Список исключений слишком длинный.");
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<string>();
        string[] lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string entry = lines[i].Trim();
            if (entry.Length == 0 || entry.Equals(DirectDomainSuffix, StringComparison.OrdinalIgnoreCase) ||
                entry.Equals("*" + DirectDomainSuffix, StringComparison.OrdinalIgnoreCase)) continue;
            TunRoutes.Prefix prefix;
            string target = TryAddressRange(entry, out prefix) ? prefix.ToString() : ParseDomain(entry, i);
            if (seen.Add(target)) entries.Add(target);
            if (entries.Count > MaxSites) throw new ProxyFailure("Можно добавить до " + MaxSites + " исключений.");
        }
        return entries.ToArray();
    }

    private static string ParseDomain(string entry, int index)
    {
        if (entry.StartsWith("*.", StringComparison.Ordinal)) entry = entry.Substring(2);
        if (entry.IndexOf("://", StringComparison.Ordinal) < 0) entry = "https://" + entry;
        Uri uri;
        if (!Uri.TryCreate(entry, UriKind.Absolute, out uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns)
            throw InvalidSite(index);
        if (!WebPorts.Contains(uri.Port))
            throw new ProxyFailure("В строке " + (index + 1) + " указан нестандартный порт. Поддерживаются порты 80 и 443.");
        string domain;
        try { domain = new IdnMapping { UseStd3AsciiRules = true }.GetAscii(uri.DnsSafeHost.TrimEnd('.')).ToLowerInvariant(); }
        catch (ArgumentException) { throw InvalidSite(index); }
        if (domain.IndexOf('.') < 0 || domain.Length > 253) throw InvalidSite(index);
        if (domain == HttpRelay.CheckHost) throw new ProxyFailure("Адрес " + HttpRelay.CheckHost + " используется для проверки IP через SG VPN.");
        return domain;
    }

    internal static bool IsDirect(string[] domains, Uri target)
    {
        if (!WebPorts.Contains(target.Port)) return false;
        if (target.HostNameType == UriHostNameType.IPv4 || target.HostNameType == UriHostNameType.IPv6)
        {
            TunRoutes.Prefix address;
            if (!TryAddressRange(target.DnsSafeHost, out address) || address.ToString() == SystemTunnel.CheckAddress + "/32")
                return false;
            return domains.Any(item => IsAddressRange(item) && TunRoutes.Prefix.Parse(item).Contains(address));
        }
        if (target.HostNameType != UriHostNameType.Dns) return false;
        string host;
        try { host = target.IdnHost.TrimEnd('.'); }
        catch (UriFormatException) { return false; }
        return !host.Equals(HttpRelay.CheckHost, StringComparison.OrdinalIgnoreCase) &&
            (host.EndsWith(DirectDomainSuffix, StringComparison.OrdinalIgnoreCase) || domains.Any(domain =>
                host.Equals(domain, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)));
    }

    internal static bool IsAddressRange(string entry) { return entry.IndexOf('/') >= 0; }

    private static bool TryAddressRange(string entry, out TunRoutes.Prefix prefix)
    {
        prefix = null;
        int slash = entry.IndexOf('/');
        string host = (slash < 0 ? entry : entry.Substring(0, slash)).Trim('[', ']');
        IPAddress address;
        if ((host.IndexOf('.') < 0 && host.IndexOf(':') < 0) || host.IndexOf('%') >= 0 ||
            !IPAddress.TryParse(host, out address)) return false;
        int maxLength = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        int length = maxLength;
        if (slash >= 0 && (!Int32.TryParse(entry.Substring(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out length) ||
            length > maxLength)) return false;
        byte[] network = address.GetAddressBytes();
        for (int bit = length; bit < maxLength; bit++)
            network[bit / 8] &= (byte)~(0x80 >> (bit % 8));
        prefix = new TunRoutes.Prefix(new IPAddress(network), length);
        return true;
    }

    private static ProxyFailure InvalidSite(int index)
    {
        return new ProxyFailure("Проверьте строку " + (index + 1) + ". Укажите домен или IP-адрес.");
    }
}
