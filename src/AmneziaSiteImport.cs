using System;
using System.IO;
using System.Text;
using Microsoft.Win32;

internal static class AmneziaSiteImport
{
    private const string SettingsKey = @"Software\AmneziaVPN.ORG\AmneziaVPN\Conf";
    private const string Envelope = "@Variant(";
    private const int MaxBytes = 1024 * 1024;
    private const uint QtMap = 8, QtList = 9, QtString = 10, QtStringList = 11;
    private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

    internal static string[] Read()
    {
        using (var key = Registry.CurrentUser.OpenSubKey(SettingsKey, false))
            return Decode(key == null ? null : key.GetValue("ExceptSites"));
    }

    // QSettings stores QVariantMap as a Latin-1 Qt 4.0 data stream inside a UTF-16 registry value.
    // The map keys are the entries. The values are resolved addresses cached by Amnezia.
    internal static string[] Decode(object value)
    {
        if (value == null) return new string[0];
        var raw = value as byte[];
        if (raw != null && (raw.Length > MaxBytes || raw.Length % 2 != 0)) throw InvalidList();
        string text = raw == null ? value as string : Encoding.Unicode.GetString(raw);
        if (text == null || text.Length > MaxBytes / 2) throw InvalidList();
        text = text.TrimEnd('\0');
        if (!text.StartsWith(Envelope, StringComparison.Ordinal) || !text.EndsWith(")", StringComparison.Ordinal))
            throw InvalidList();
        var payload = Latin1.GetBytes(text.Substring(Envelope.Length, text.Length - Envelope.Length - 1));
        using (var stream = new MemoryStream(payload, false))
        {
            if (ReadUInt(stream) != QtMap) throw InvalidList();
            var entries = new string[ReadCount(stream)];
            for (int i = 0; i < entries.Length; i++)
            {
                entries[i] = ReadText(stream);
                if (String.IsNullOrWhiteSpace(entries[i]) || entries[i].IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                    throw InvalidList();
                SkipValue(stream, ReadUInt(stream));
            }
            if (stream.Position != stream.Length) throw InvalidList();
            return entries;
        }
    }

    private static void SkipValue(MemoryStream stream, uint type)
    {
        if (type == QtString) { ReadText(stream); return; }
        if (type != QtList && type != QtStringList) throw InvalidList();
        int count = ReadCount(stream);
        for (int i = 0; i < count; i++)
        {
            if (type == QtList && ReadUInt(stream) != QtString) throw InvalidList();
            ReadText(stream);
        }
    }

    private static int ReadCount(MemoryStream stream)
    {
        uint count = ReadUInt(stream);
        if (count > (stream.Length - stream.Position) / 4) throw InvalidList();
        return (int)count;
    }

    private static string ReadText(MemoryStream stream)
    {
        uint length = ReadUInt(stream);
        if (length == UInt32.MaxValue) return "";
        if (length % 2 != 0 || length > stream.Length - stream.Position) throw InvalidList();
        var bytes = new byte[(int)length];
        stream.Read(bytes, 0, bytes.Length);
        return Encoding.BigEndianUnicode.GetString(bytes);
    }

    private static uint ReadUInt(MemoryStream stream)
    {
        if (stream.Length - stream.Position < 4) throw InvalidList();
        uint value = 0;
        for (int i = 0; i < 4; i++) value = (value << 8) | (uint)stream.ReadByte();
        return value;
    }

    private static ProxyFailure InvalidList()
    {
        return new ProxyFailure("Не удалось прочитать список Amnezia. Формат данных не поддерживается.");
    }
}
