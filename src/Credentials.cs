using System;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;

internal static class Credentials
{
    internal const string Target = "SG VPN Public/IPRoyal";
    internal static ProxyProfile Profile { get; set; }
    private const uint Generic = 1;
    private const uint LocalMachineForCurrentUser = 2;
    private const int NotFound = 1168;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes;
        public string TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool ReadNative(string target, uint type, uint flags, out IntPtr result);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WriteNative(ref Credential input, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DeleteNative(string target, uint type, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void FreeNative(IntPtr result);

    internal static NetworkCredential Read(string target = Target)
    {
        ProxyProfile profile;
        var credential = Read(target, out profile);
        if (target != Target) return credential;
        Profile = profile;
        return Profile == null ? null : credential;
    }

    internal static NetworkCredential Read(string target, out ProxyProfile profile)
    {
        profile = null;
        IntPtr result;
        if (!ReadNative(target, Generic, 0, out result))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == NotFound) return null;
            throw new Win32Exception(error);
        }

        try
        {
            var entry = (Credential)Marshal.PtrToStructure(result, typeof(Credential));
            if (entry.Blob == IntPtr.Zero || entry.BlobSize == 0) return null;
            try
            {
                profile = ProxyProfile.Read(entry.Comment);
                return new NetworkCredential(entry.UserName, Marshal.PtrToStringUni(entry.Blob, (int)entry.BlobSize / 2));
            }
            finally
            {
                for (int i = 0; i < entry.BlobSize; i++) Marshal.WriteByte(entry.Blob, i, 0);
            }
        }
        finally { FreeNative(result); }
    }

    internal static void Save(string user, string password, string target = Target, ProxyProfile profile = null)
    {
        if (String.IsNullOrWhiteSpace(user) || user.IndexOf(':') >= 0 ||
            String.IsNullOrEmpty(password) || user.Length > 256 || password.Length > 512 ||
            HasControl(user) || HasControl(password))
            throw new ArgumentException("Введите логин и пароль из заказа IPRoyal отдельными значениями.");
        if (target == Target && profile == null) throw new ArgumentException("Укажите адрес и порты прокси IPRoyal.");

        IntPtr blob = Marshal.StringToCoTaskMemUni(password);
        try
        {
            var entry = new Credential
            {
                Type = Generic,
                TargetName = target,
                Comment = profile == null ? null : profile.Format(),
                Blob = blob,
                BlobSize = (uint)Encoding.Unicode.GetByteCount(password),
                Persist = LocalMachineForCurrentUser,
                UserName = user
            };
            if (!WriteNative(ref entry, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (target == Target) Profile = profile;
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
    }

    internal static void Delete(string target = Target)
    {
        if (DeleteNative(target, Generic, 0)) return;
        int error = Marshal.GetLastWin32Error();
        if (error != NotFound) throw new Win32Exception(error);
    }

    private static bool HasControl(string value)
    {
        foreach (char character in value)
            if (Char.IsControl(character)) return true;
        return false;
    }
}
