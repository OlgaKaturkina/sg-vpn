using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

internal sealed class ConnectionLog
{
    private const int MaxBytes = 1024 * 1024;
    private static readonly object Gate = new object();
    private static readonly int ProcessId = GetProcessId();
    private static readonly Encoding Utf8 = new UTF8Encoding(false);
    internal static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SG VPN Public", "Logs", "connection.log");

    private readonly string path, mode;
    private readonly string id = Guid.NewGuid().ToString("N").Substring(0, 8);
    private string stage = "Начало";

    internal ConnectionLog(string mode, string path = null)
    {
        this.mode = mode;
        this.path = path ?? FilePath;
    }

    internal void Step(string name)
    {
        stage = name;
        Record("Начало этапа");
    }

    internal void Fail(string reason, Exception error)
    {
        var line = new StringBuilder("Ошибка. ").Append(reason);
        for (int depth = 0; error != null && depth < 4; depth++, error = error.InnerException)
        {
            line.Append(" [").Append(error.GetType().Name);
            var socket = error as SocketException;
            var web = error as WebException;
            var win32 = error as Win32Exception;
            if (socket != null) line.Append(' ').Append(socket.SocketErrorCode).Append(' ').Append((int)socket.SocketErrorCode);
            else if (web != null)
            {
                line.Append(' ').Append(web.Status);
                var response = web.Response as HttpWebResponse;
                if (response != null) line.Append(" HTTP ").Append((int)response.StatusCode);
            }
            else if (win32 != null)
                line.Append(" Win32 ").Append(win32.NativeErrorCode < 0 ?
                    "0x" + win32.NativeErrorCode.ToString("X8") : win32.NativeErrorCode.ToString());
            else line.Append(" 0x").Append(error.HResult.ToString("X8"));
            line.Append(']');
        }
        Record(line.ToString());
    }

    // Callers supply app-defined text only. Raw exceptions and proxy responses may contain secrets.
    internal void Record(string message)
    {
        string line = String.Format("{0:O}  pid={1}  {2}  {3}  {4}  {5}",
            DateTimeOffset.Now, ProcessId, id, mode, stage, message.Replace('\r', ' ').Replace('\n', ' '));
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var current = new FileInfo(path);
                if (current.Exists && current.Length >= MaxBytes)
                {
                    File.Copy(path, path + ".1", true);
                    File.WriteAllText(path, "", Utf8);
                }
                File.AppendAllText(path, line + Environment.NewLine, Utf8);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static int GetProcessId()
    {
        using (var process = Process.GetCurrentProcess()) return process.Id;
    }
}
