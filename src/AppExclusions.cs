using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

internal static class AppExclusions
{
    internal static readonly string ListPath = Path.Combine(SiteExclusions.DirectoryPath, "AppExclusions.txt");

    internal static string[] Read(string path)
    {
        if (!File.Exists(path)) return new string[0];
        if (new FileInfo(path).Length > 512 * 1024) throw new ProxyFailure("Список приложений слишком большой.");
        return Normalize(File.ReadAllLines(path, Encoding.UTF8));
    }

    internal static string[] Normalize(IEnumerable<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var line in paths)
        {
            if (String.IsNullOrWhiteSpace(line)) continue;
            string path = line.Trim();
            if (path.Length < 8 || path.Length > 1024 || !Char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOfAny(new[] { '*', '?', '/', ':' }, 2) >= 0 ||
                !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                path.Split('\\').Any(part => part.Length == 0 || part.EndsWith(".") || part.EndsWith(" ")))
                throw new ProxyFailure("Выберите файл .exe с полным путём на локальном диске.");
            if (String.Equals(path, System.Windows.Forms.Application.ExecutablePath, StringComparison.OrdinalIgnoreCase))
                throw new ProxyFailure("SG VPN нельзя исключить из собственного туннеля.");
            if (seen.Add(path)) result.Add(path);
            if (result.Count > 128) throw new ProxyFailure("Можно исключить до 128 приложений.");
        }
        return result.ToArray();
    }
}
