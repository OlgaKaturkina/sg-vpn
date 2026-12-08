using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

internal sealed class TransportProfile
{
    internal const string Awg = "AmneziaWG";
    internal const string Vless = "VLESS Reality";

    public string Id { get; set; }
    public string Country { get; set; }
    public string Protocol { get; set; }
    public string Config { get; set; }

    internal EmbeddedAmnezia GetConnection()
    {
        if (Protocol == Awg) return EmbeddedAmnezia.Parse(Config);
        if (Protocol == Vless) return EmbeddedAmnezia.ParseVless(Config);
        throw new ProxyFailure("Выберите профиль с поддерживаемым протоколом.");
    }
}

internal sealed class TransportCatalog
{
    public List<TransportProfile> Profiles { get; set; }
    public string SelectedId { get; set; }
    public string Ipv6ProfileId { get; set; }

    public TransportCatalog() { Profiles = new List<TransportProfile>(); }

    internal TransportProfile Selected()
    {
        return Profiles.FirstOrDefault(profile => profile.Id == SelectedId) ?? Profiles.FirstOrDefault();
    }

    internal TransportProfile Find(string country, string protocol)
    {
        return Profiles.FirstOrDefault(profile => String.Equals(profile.Country, country, StringComparison.OrdinalIgnoreCase)
            && profile.Protocol == protocol);
    }

    internal TransportProfile Add(string country, string protocol, string configuration)
    {
        country = (country ?? "").Trim();
        if (country.Length == 0 || country.Length > 64 || country.Any(Char.IsControl))
            throw new ProxyFailure("Укажите название страны или локации, до 64 символов.");
        if (String.IsNullOrWhiteSpace(configuration))
            throw new ProxyFailure("Добавьте конфигурацию для выбранного протокола.");
        configuration = configuration.Trim();
        if (configuration.StartsWith("vpn://", StringComparison.OrdinalIgnoreCase))
            throw new ProxyFailure("Это ключ подписки Amnezia. Здесь нужен файл .conf для устройства или ссылка VLESS.");
        if (protocol == TransportProfile.Awg)
            configuration = String.Join("\n", configuration.Split('\n')
                .Select(line => line.Split('#')[0].Trim()).Where(line => line.Length != 0));
        if (protocol == TransportProfile.Vless) configuration = configuration.Split('#')[0];

        var existing = Find(country, protocol);
        var sameCountry = Profiles.FirstOrDefault(saved => String.Equals(saved.Country, country, StringComparison.OrdinalIgnoreCase));
        var profile = new TransportProfile {
            Id = existing == null ? Guid.NewGuid().ToString("N") : existing.Id,
            Country = sameCountry == null ? country : sameCountry.Country, Protocol = protocol, Config = configuration
        };
        profile.GetConnection();
        if (existing == null) Profiles.Add(profile);
        else Profiles[Profiles.IndexOf(existing)] = profile;
        SelectedId = profile.Id;
        return profile;
    }
}

internal sealed class TransportProfileStore
{
    private readonly string path;
    private readonly bool migrate;

    internal TransportProfileStore(string directory = null)
    {
        migrate = directory == null;
        path = Path.Combine(directory ?? EmbeddedAmnezia.ProfileDirectory, "TransportProfiles.dpapi");
    }

    internal TransportCatalog Read()
    {
        if (!File.Exists(path))
        {
            var catalog = new TransportCatalog();
            if (migrate && EmbeddedAmnezia.HasLegacyProfile)
            {
                var profile = catalog.Add("Импортированный профиль", TransportProfile.Awg, EmbeddedAmnezia.LoadLegacyExport());
                profile.Id = "amneziawg-original";
                catalog.SelectedId = profile.Id;
            }
            return catalog;
        }
        byte[] clear = null;
        try
        {
            clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            var catalog = new JavaScriptSerializer().Deserialize<TransportCatalog>(Encoding.UTF8.GetString(clear));
            if (catalog == null || catalog.Profiles == null || catalog.Profiles.Any(p => p == null ||
                String.IsNullOrWhiteSpace(p.Country) || String.IsNullOrWhiteSpace(p.Id)))
                throw new ProxyFailure("Список защищённых профилей повреждён.");
            return catalog;
        }
        catch (CryptographicException) { throw new ProxyFailure("Windows не открыла защищённый список профилей."); }
        catch (ArgumentException) { throw new ProxyFailure("Не удалось прочитать список профилей."); }
        catch (InvalidOperationException) { throw new ProxyFailure("Не удалось прочитать список профилей."); }
        finally { if (clear != null) Array.Clear(clear, 0, clear.Length); }
    }

    internal void Save(TransportCatalog catalog)
    {
        byte[] clear = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(catalog));
        try
        {
            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temporary, encrypted);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { Array.Clear(clear, 0, clear.Length); }
    }
}
