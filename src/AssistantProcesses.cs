using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

internal static class AssistantProcesses
{
    internal static bool IsCandidate(string name)
    {
        return name == "chatgpt" || name == "codex" || name == "codex-code-mode-host" ||
            name == "codex-command-runner" || name == "codex-computer-use-swift" || name == "node_repl" ||
            name == "antigravity" || name == "agy" || name == "language_server";
    }

    private static readonly string CodexPackageRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"WindowsApps\OpenAI.Codex_");

    internal static bool IsCodexResource(string path)
    {
        if (String.IsNullOrEmpty(path)) return false;
        if (!path.StartsWith(CodexPackageRoot, StringComparison.OrdinalIgnoreCase)) return false;
        int folderEnd = path.IndexOf('\\', CodexPackageRoot.Length);
        return folderEnd >= 0 && path.Substring(folderEnd).StartsWith(@"\app\resources\", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool Matches(string name, string path, string product)
    {
        if (String.IsNullOrEmpty(path) || !IsCandidate(name)) return false;
        if (name == "chatgpt") return String.Equals(product, "Codex", StringComparison.OrdinalIgnoreCase);
        if (name == "antigravity") return String.Equals(product, "Antigravity", StringComparison.OrdinalIgnoreCase);
        if (name == "language_server")
            return path.EndsWith(@"\antigravity\resources\bin\language_server.exe", StringComparison.OrdinalIgnoreCase);
        if (name == "agy")
            return path.EndsWith(@"\agy\bin\agy.exe", StringComparison.OrdinalIgnoreCase);
        if (name == "codex" && (String.Equals(product, "Codex", StringComparison.OrdinalIgnoreCase) ||
            path.IndexOf(@"\@openai\codex\", StringComparison.OrdinalIgnoreCase) >= 0 ||
            (path.StartsWith(CodexPackageRoot, StringComparison.OrdinalIgnoreCase) &&
                path.EndsWith(@"\app\Codex.exe", StringComparison.OrdinalIgnoreCase)))) return true;
        return IsCodexResource(path);
    }

    internal static bool Close()
    {
        Process[] processes;
        int session;
        SecurityIdentifier user;
        try
        {
            using (var current = Process.GetCurrentProcess()) session = current.SessionId;
            using (var identity = WindowsIdentity.GetCurrent()) user = identity.User;
            processes = Process.GetProcesses();
        }
        catch (Win32Exception) { return false; }
        try
        {
            var targets = new List<Process>();
            bool complete = true;
            foreach (var process in processes)
            {
                try
                {
                    if (process.SessionId != session) continue;
                    string name = process.ProcessName.ToLowerInvariant();
                    if (!IsCandidate(name)) continue;
                    string path = DesktopClientStatus.ReadIdentity("path", process.MainModule);
                    if (path == null) { complete = false; continue; }
                    string product = name == "chatgpt" || name == "antigravity" || name == "codex"
                        ? DesktopClientStatus.ReadIdentity("chatgpt", process.MainModule) : null;
                    if (Matches(name, path, product) && BelongsToUser(process, user)) targets.Add(process);
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { complete = false; }
                catch (IOException) { complete = false; }
            }
            if (!CloseTargets(targets)) complete = false;
            var remaining = DesktopClientStatus.Read();
            return complete && remaining.Codex == ClientState.Stopped && remaining.Antigravity == ClientState.Stopped;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static bool BelongsToUser(Process process, SecurityIdentifier user)
    {
        IntPtr token;
        if (!OpenProcessToken(process.Handle, 8, out token)) throw new Win32Exception();
        try
        {
            using (var owner = new WindowsIdentity(token)) return user != null && user.Equals(owner.User);
        }
        finally { CloseHandle(token); }
    }

    internal static bool CloseTargets(IList<Process> targets)
    {
        bool complete = true;
        foreach (var process in targets)
        {
            try { if (!process.HasExited && process.MainWindowHandle != IntPtr.Zero) process.CloseMainWindow(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { complete = false; }
        }
        var timer = Stopwatch.StartNew();
        foreach (var process in targets)
        {
            try
            {
                if (process.WaitForExit(Math.Max(0, 2500 - (int)timer.ElapsedMilliseconds))) continue;
                process.Kill();
            }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { complete = false; }
        }
        foreach (var process in targets)
        {
            try { if (!process.WaitForExit(Math.Max(0, 4500 - (int)timer.ElapsedMilliseconds))) complete = false; }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { complete = false; }
        }
        return complete;
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint desiredAccess, out IntPtr token);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
