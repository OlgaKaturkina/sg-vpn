using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.Win32;

internal sealed class SessionTimeZone
{
    private const string Singapore = "Singapore Standard Time";
    private const string NoDst = "_dstoff";
    private readonly string directory, journal, preference, mutexName;
    private readonly Func<string> readZone;
    private readonly Action<string> writeZone;
    private Mutex lease;

    internal SessionTimeZone() : this(Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "SG VPN Public"), ReadWindowsZone, SetWindowsZone, @"Global\SG VPN Public Session Time Zone") { }

    internal SessionTimeZone(string directory, Func<string> readZone, Action<string> writeZone, string sharedMutexName = null)
    {
        this.directory = directory;
        mutexName = sharedMutexName ?? @"Local\SG VPN Zone " + Path.GetFileName(directory);
        journal = Path.Combine(directory, "session-time-zone.original");
        preference = Path.Combine(directory, "session-time-zone.enabled");
        this.readZone = readZone;
        this.writeZone = writeZone;
    }

    internal bool Enabled
    {
        get { return File.Exists(preference); }
        set
        {
            if (value == Enabled) return;
            if (!value) { File.Delete(preference); return; }
            Directory.CreateDirectory(directory);
            using (File.Open(preference, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read)) { }
        }
    }

    private Mutex Acquire()
    {
        var mutex = new Mutex(false, mutexName);
        try
        {
            try { if (mutex.WaitOne(0)) return mutex; }
            catch (AbandonedMutexException) { return mutex; }
            throw new IOException("Часовым поясом управляет другой сеанс SG VPN.");
        }
        catch { mutex.Dispose(); throw; }
    }

    private static void Release(Mutex mutex)
    {
        mutex.ReleaseMutex();
        mutex.Dispose();
    }

    internal void Begin()
    {
        if (lease != null) throw new InvalidOperationException("Сеанс часового пояса уже активен.");
        lease = Acquire();
        try
        {
            if (File.Exists(journal)) throw new IOException("Сначала завершите восстановление часового пояса.");
            string original = readZone();
            if (original == Singapore) return;
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(original);
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(data, 0, data.Length);
                    file.Flush(true);
                }
                File.Move(temp, journal);
            }
            finally { File.Delete(temp); }
            try { writeZone(Singapore); }
            catch { RestoreIfOwned(); throw; }
        }
        catch
        {
            Release(lease);
            lease = null;
            throw;
        }
    }

    internal void End()
    {
        if (lease == null) return;
        try { RestoreIfOwned(); }
        finally { Release(lease); lease = null; }
    }

    private void RestoreIfOwned()
    {
        if (!File.Exists(journal)) return;
        if (readZone() == Singapore) writeZone(File.ReadAllText(journal));
        File.Delete(journal);
    }

    internal bool NeedsRecovery()
    {
        if (!File.Exists(journal)) return false;
        var guard = Acquire();
        try
        {
            if (!File.Exists(journal)) return false;
            if (readZone() == Singapore) return true;
            File.Delete(journal);
            return false;
        }
        finally { Release(guard); }
    }

    internal void Recover()
    {
        var guard = Acquire();
        try { RestoreIfOwned(); }
        finally { Release(guard); }
    }

    internal void KeepCurrent()
    {
        var guard = Acquire();
        try { if (File.Exists(journal)) File.Delete(journal); }
        finally { Release(guard); }
    }

    private static string ReadWindowsZone()
    {
        string id = RunTzUtil("/g").Trim();
        if (id.EndsWith(NoDst, StringComparison.OrdinalIgnoreCase)) return id;
        object disabled = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\TimeZoneInformation",
            "DynamicDaylightTimeDisabled", 0);
        return Convert.ToInt32(disabled) != 0 && id != Singapore ? id + NoDst : id;
    }

    private static void SetWindowsZone(string id)
    {
        string name = id.EndsWith(NoDst, StringComparison.OrdinalIgnoreCase)
            ? id.Substring(0, id.Length - NoDst.Length) : id;
        // Only pass an installed Windows zone ID to the elevated Windows utility.
        if (id.IndexOf('"') >= 0 || !TimeZoneInfo.GetSystemTimeZones().Any(zone => zone.Id == name))
            throw new IOException("Windows не распознала сохранённый часовой пояс.");
        RunTzUtil("/s \"" + id + "\"");
        TimeZoneInfo.ClearCachedData();
    }

    private static string RunTzUtil(string arguments)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "tzutil.exe"), arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        using (var process = Process.Start(info))
        {
            string result = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) throw new Win32Exception(process.ExitCode, "Windows не выполнила команду часового пояса.");
            return result;
        }
    }
}
