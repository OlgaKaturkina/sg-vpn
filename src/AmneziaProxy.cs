using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Automation;

internal static class AmneziaProxy
{
    private const int ApiPort = 49490;
    private const int ShowMinimizedWithoutActivation = 7;
    private static readonly string AppPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        "AmneziaVPN", "AmneziaVPN.exe");

    internal static int RunningPort(CancellationToken token)
    {
        return ReportedPort(token).GetValueOrDefault();
    }

    internal static int? ReportedPort(CancellationToken token) { return Request("ping", token); }

    internal static int Ensure(CancellationToken token)
    {
        return EnsureCore(token, () => Request("ping", token), () => Request("up", token),
            () => ActivateInApp(token), () => WaitForPort(token));
    }

    internal static int EnsureCore(CancellationToken token, Func<int?> ping, Func<int?> start,
        Func<int> activateInApp, Func<int> waitForPort)
    {
        token.ThrowIfCancellationRequested();
        int? current = ping();
        if (current.GetValueOrDefault() != 0) return current.Value;
        token.ThrowIfCancellationRequested();
        int port;
        if (current.HasValue)
        {
            start();
            port = waitForPort();
        }
        else port = activateInApp();
        token.ThrowIfCancellationRequested();
        return port;
    }

    internal static void MinimizeWindow()
    {
        // The process answering the local API may be in the tray while another instance owns the window.
        try
        {
            int sessionId = CurrentSession();
            foreach (var process in Process.GetProcessesByName("AmneziaVPN"))
                using (process)
                {
                    IntPtr window = WindowHandle(process, sessionId);
                    if (window != IntPtr.Zero) ShowWindowAsync(window, ShowMinimizedWithoutActivation);
                }
        }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    internal static int? ParsePort(string json)
    {
        try
        {
            var data = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
            object state, port;
            if (data == null || !data.TryGetValue("status", out state) || state as string != "ok" ||
                !data.TryGetValue("proxyPort", out port)) return null;
            if (port == null) return 0;
            int result;
            return Int32.TryParse(Convert.ToString(port, CultureInfo.InvariantCulture), NumberStyles.None,
                CultureInfo.InvariantCulture, out result) && result >= 1024 && result <= 65535 ? (int?)result : null;
        }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static int? Request(string action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (SystemTunnel.LocalPortOwner(ApiPort, AppPath) == 0) return null;
        var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + ApiPort + "/api/v1/" + action);
        request.Proxy = null;
        request.Timeout = request.ReadWriteTimeout = action == "ping" ? 1600 : 10000;
        request.AllowAutoRedirect = request.KeepAlive = false;
        request.MaximumResponseHeadersLength = 8;
        if (action == "up") { request.Method = "POST"; request.ContentLength = 0; }
        using (token.Register(request.Abort))
        {
            try
            {
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream()))
                {
                    var body = new char[2048];
                    return ParsePort(new string(body, 0, reader.ReadBlock(body, 0, body.Length)));
                }
            }
            catch (WebException) { token.ThrowIfCancellationRequested(); return null; }
            catch (IOException) { token.ThrowIfCancellationRequested(); return null; }
        }
    }

    private static int WaitForPort(CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 24)
        {
            int port = RunningPort(token);
            if (port != 0) return port;
            Pause(token);
        }
        throw new ProxyFailure("Amnezia не запустила локальный прокси. Проверьте подключение и подписку Premium.");
    }

    private static int ActivateInApp(CancellationToken token)
    {
        using (var process = Open(token))
        {
            var clock = Stopwatch.StartNew();
            string last = "";
            long lastAt = -5000;
            bool refreshed = false;
            while (clock.Elapsed.TotalSeconds < 48)
            {
                token.ThrowIfCancellationRequested();
                int? port = Request("ping", token);
                if (port.GetValueOrDefault() != 0) return port.Value;
                if (port == 0) { Request("up", token); return WaitForPort(token); }
                if (process.HasExited) throw new ProxyFailure("AmneziaVPN закрылась во время подключения.");

                try
                {
                    process.Refresh();
                    IntPtr handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero) { Pause(token); continue; }
                    var window = AutomationElement.FromHandle(handle);
                    var bounds = window.Current.BoundingRectangle;
                    var elements = window.FindAll(TreeScope.Descendants, Condition.TrueCondition).Cast<AutomationElement>()
                        .Where(e => !e.Current.IsOffscreen && e.Current.IsEnabled && bounds.IntersectsWith(e.Current.BoundingRectangle)).ToArray();
                    var buttons = elements.Where(e => e.Current.ControlType == ControlType.Button).ToArray();
                    var row = elements.FirstOrDefault(e => e.Current.ControlType == ControlType.ListItem &&
                        Named(e, "Локальный прокси", "Local proxy"));
                    var back = buttons.FirstOrDefault(e => Named(e, "Назад", "Back"));
                    AutomationElement target = null;
                    string action = "back";

                    if (row != null)
                    {
                        var box = row.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.CheckBox));
                        if (box != null && box.Current.IsEnabled && !box.Current.IsOffscreen)
                        {
                            object pattern;
                            if (!box.TryGetCurrentPattern(TogglePattern.Pattern, out pattern))
                                throw new ProxyFailure("Amnezia не сообщила состояние переключателя локального прокси.");
                            var state = ((TogglePattern)pattern).Current.ToggleState;
                            if (state == ToggleState.Off)
                            {
                                // In this Qt control only an actual click triggers the proxy startup handler.
                                Click(box, handle, token);
                                return WaitForPort(token);
                            }
                            if (refreshed)
                            {
                                Pause(token);
                                continue;
                            }
                            if (state != ToggleState.On || back == null)
                                throw new ProxyFailure("Amnezia показывает включённый прокси, но его порт недоступен.");
                            target = back;
                            action = "refresh";
                        }
                        else { target = row; action = "local-proxy"; }
                    }
                    else if (elements.Any(e => IdContains(e, "SearchFieldType")) && elements.Any(e => Named(e, "Сортировка", "Sort")))
                    {
                        target = Single(buttons.Where(e => e.Current.Name == "" && IdContains(e, "IconButtonType") &&
                            e.Current.BoundingRectangle.Top < bounds.Top + 110 &&
                            e.Current.BoundingRectangle.Left > bounds.Left + bounds.Width / 2));
                        action = "location-settings";
                    }
                    else if (buttons.Any(e => IdContains(e, "ConnectButton")))
                    {
                        target = Single(buttons.Where(e => IdContains(e, "HomeInfoButton") &&
                            e.Current.Name.IndexOf("туннелирован", StringComparison.OrdinalIgnoreCase) < 0 &&
                            e.Current.Name.IndexOf("tunnel", StringComparison.OrdinalIgnoreCase) < 0 &&
                            !Named(e, "AmneziaWG", "VLESS", "WireGuard", "OpenVPN", "Logging enabled", "Логирование включено")));
                        action = "locations";
                    }
                    else target = back;

                    if (target != null && (action != last || clock.ElapsedMilliseconds - lastAt >= 3000))
                    {
                        Press(target, handle, token);
                        last = action;
                        lastAt = clock.ElapsedMilliseconds;
                        if (action == "refresh") refreshed = true;
                    }
                }
                catch (ElementNotAvailableException) { }
                Pause(token);
            }
        }
        throw new ProxyFailure("Не удалось автоматически открыть «Локальный прокси» в Amnezia Premium.");
    }

    private static Process Open(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!File.Exists(AppPath)) throw new ProxyFailure("AmneziaVPN не найдена в Program Files.");
        int sessionId = CurrentSession();
        var existing = RestoreExistingWindow(sessionId);
        if (existing != null) return existing;
        using (Process.Start(new ProcessStartInfo(AppPath) { UseShellExecute = true })) { }
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < 15)
        {
            token.ThrowIfCancellationRequested();
            existing = RestoreExistingWindow(sessionId);
            if (existing != null) return existing;
            Pause(token);
        }
        throw new ProxyFailure("AmneziaVPN запущена, но её окно не появилось.");
    }

    private static Process RestoreExistingWindow(int sessionId)
    {
        Process[] candidates = Process.GetProcessesByName("AmneziaVPN");
        Process selected = null;
        try
        {
            foreach (var process in candidates)
            {
                IntPtr window = WindowHandle(process, sessionId);
                if (window == IntPtr.Zero) continue;
                ShowWindowAsync(window, 9);
                selected = process;
                return selected;
            }
            return null;
        }
        finally { foreach (var process in candidates) if (process != selected) process.Dispose(); }
    }

    private static int CurrentSession()
    {
        using (var self = Process.GetCurrentProcess()) return self.SessionId;
    }

    private static IntPtr WindowHandle(Process process, int sessionId)
    {
        try
        {
            if (process.SessionId == sessionId && SameExecutable(process)) return process.MainWindowHandle;
        }
        catch (Win32Exception) { }
        catch (InvalidOperationException) { }
        return IntPtr.Zero;
    }

    private static bool SameExecutable(Process process)
    {
        try { return String.Equals(process.MainModule.FileName, AppPath, StringComparison.OrdinalIgnoreCase); }
        catch (Win32Exception) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static AutomationElement Single(IEnumerable<AutomationElement> elements)
    {
        var list = elements.Take(2).ToArray();
        return list.Length == 1 ? list[0] : null;
    }
    private static bool IdContains(AutomationElement element, string value) { return element.Current.AutomationId.Contains(value); }
    private static bool Named(AutomationElement element, params string[] names) { return names.Contains(element.Current.Name, StringComparer.OrdinalIgnoreCase); }
    private static void Pause(CancellationToken token) { if (token.WaitHandle.WaitOne(375)) token.ThrowIfCancellationRequested(); }

    private static void Press(AutomationElement element, IntPtr handle, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        object pattern;
        if (element.TryGetCurrentPattern(InvokePattern.Pattern, out pattern)) ((InvokePattern)pattern).Invoke();
        else Click(element, handle, token);
    }

    private static void Click(AutomationElement element, IntPtr handle, CancellationToken token)
    {
        ShowWindowAsync(handle, 9);
        SetForegroundWindow(handle);
        if (GetForegroundWindow() != handle)
            throw new ProxyFailure("Windows не разрешила активировать окно Amnezia. Откройте его и повторите подключение.");
        var window = AutomationElement.FromHandle(handle);
        System.Windows.Point point;
        if (!element.TryGetClickablePoint(out point) || !window.Current.BoundingRectangle.Contains(point))
            throw new ProxyFailure("Кнопка Amnezia недоступна в текущем окне.");
        token.ThrowIfCancellationRequested();
        Point old;
        bool restore = GetCursorPos(out old);
        if (!SetCursorPos((int)point.X, (int)point.Y))
            throw new ProxyFailure("Не удалось нажать кнопку в окне Amnezia.");
        try
        {
            if (GetForegroundWindow() != handle) throw new ProxyFailure("Окно Amnezia потеряло фокус. Повторите подключение.");
            mouse_event(2, 0, 0, 0, UIntPtr.Zero);
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
        }
        finally
        {
            Point current;
            if (restore && GetCursorPos(out current) && current.X == (int)point.X && current.Y == (int)point.Y)
                SetCursorPos(old.X, old.Y);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extra);
}
