using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal sealed class BrowserSession : IDisposable
{
    private const int ExtendedLimitInformation = 9;
    private const uint KillOnJobClose = 0x2000;
    private const int JobListAttribute = 0x0002000D;
    private const uint ExtendedStartupInfoPresent = 0x00080000;
    private IntPtr job;

    internal static string Find(bool edge)
    {
        string path = edge ? @"Microsoft\Edge\Application\msedge.exe" : @"Google\Chrome\Application\chrome.exe";
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData })
        {
            string directory = Environment.GetFolderPath(root);
            if (String.IsNullOrEmpty(directory)) continue;
            string candidate = Path.Combine(directory, path);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }

    internal BrowserSession()
    {
        job = CreateJobObject(IntPtr.Zero, null);
        if (job == IntPtr.Zero) throw NativeError();
        var limits = new ExtendedLimits();
        limits.Basic.Flags = KillOnJobClose;
        if (!SetInformationJobObject(job, ExtendedLimitInformation, ref limits, Marshal.SizeOf(typeof(ExtendedLimits))))
        {
            var error = NativeError();
            Dispose();
            throw error;
        }
    }

    internal void Open(string browser, string profile, string proxy)
    {
        Directory.CreateDirectory(profile);
        var arguments = new StringBuilder();
        arguments.Append('"').Append(browser).Append("\" --user-data-dir=\"").Append(profile).Append('"')
            .Append(" --proxy-server=http://").Append(proxy)
            .Append(" --disable-quic --force-webrtc-ip-handling-policy=disable_non_proxied_udp")
            .Append(" --no-first-run --no-default-browser-check --disable-extensions --disable-background-networking")
            .Append(" --hide-crash-restore-bubble --new-window \"").Append(HttpRelay.CheckUrl).Append('"');
        Start(browser, arguments);
    }

    internal int Start(string executable, StringBuilder arguments, bool hidden = false)
    {
        if (job == IntPtr.Zero) throw new ObjectDisposedException("BrowserSession");
        IntPtr size = IntPtr.Zero;
        InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
        if (size == IntPtr.Zero) throw NativeError();
        IntPtr list = Marshal.AllocHGlobal(size);
        IntPtr jobValue = IntPtr.Zero;
        bool initialized = false;
        try
        {
            jobValue = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(jobValue, job);
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size)) throw NativeError();
            initialized = true;
            if (!UpdateProcThreadAttribute(list, 0, new IntPtr(JobListAttribute), jobValue, new IntPtr(IntPtr.Size),
                IntPtr.Zero, IntPtr.Zero)) throw NativeError();
            var startup = new StartupInfoEx();
            startup.Info.Size = Marshal.SizeOf(typeof(StartupInfoEx));
            startup.AttributeList = list;
            ProcessInfo process;
            uint flags = ExtendedStartupInfoPresent | (hidden ? 0x08000000u : 0u);
            if (!CreateProcess(executable, arguments, IntPtr.Zero, IntPtr.Zero, false, flags,
                IntPtr.Zero, Path.GetDirectoryName(executable), ref startup, out process)) throw NativeError();
            CloseHandle(process.Process);
            CloseHandle(process.Thread);
            return process.ProcessId;
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(list);
            if (jobValue != IntPtr.Zero) Marshal.FreeHGlobal(jobValue);
            Marshal.FreeHGlobal(list);
        }
    }

    public void Dispose()
    {
        if (job == IntPtr.Zero) return;
        CloseHandle(job);
        job = IntPtr.Zero;
    }

    private static Win32Exception NativeError() { return new Win32Exception(Marshal.GetLastWin32Error()); }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, XCount, YCount, FillAttribute, Flags;
        public short ShowWindow, ReservedSize;
        public IntPtr Reserved2, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public StartupInfo Info;
        public IntPtr AttributeList;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass, ref ExtendedLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size,
        IntPtr previous, IntPtr previousSize);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string executable, StringBuilder arguments, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string directory,
        ref StartupInfoEx startup, out ProcessInfo process);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}
