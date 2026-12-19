using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Locara.Core;

namespace Locara.Desktop;

internal static class ProviderCredentials
{
    private const uint Generic = 1;
    private const uint LocalMachine = 2;
    private const int NotFound = 1168;

    private static string ReadTarget(string target)
    {
        if (!CredRead(target, Generic, 0, out nint pointer))
        {
            int error = Marshal.GetLastWin32Error();
            if (error == NotFound) return "";
            throw new Win32Exception(error);
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            return Marshal.PtrToStringUni(credential.Secret, checked((int)credential.Size / 2)) ?? "";
        }
        finally { CredFree(pointer); }
    }

    internal static string Read(ProviderOptions options, string? profileId = null) =>
        ProviderCredentialScope.Read(options, profileId, ReadTarget);

    internal static void Write(ProviderOptions options, string? profileId = null)
    {
        if (options.ApiKey.Length == 0 || options.ApiKey.Length > 1280)
            throw new ArgumentException(StudioStrings.L("أدخل مفتاحاً صالحاً للحفظ في Windows.", "Enter a valid key to save in Windows."));
        string target = ProviderCredentialScope.Target(options, profileId);
        nint pointer = Marshal.StringToCoTaskMemUni(options.ApiKey);
        try
        {
            var credential = new Credential
            {
                Type = Generic, Target = target, Size = checked((uint)options.ApiKey.Length * 2),
                Secret = pointer, Persist = LocalMachine, UserName = "Locara"
            };
            if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(pointer); }
    }

    internal static void DeleteTarget(string target)
    {
        if (!CredDelete(target, Generic, 0))
        {
            int error = Marshal.GetLastWin32Error();
            if (error != NotFound) throw new Win32Exception(error);
        }
    }

    internal static void Delete(ProviderOptions options, string? profileId = null, bool deleteLegacy = true) =>
        ProviderCredentialScope.Delete(options, profileId, deleteLegacy, DeleteTarget);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string Target;
        public nint Comment;
        public FILETIME LastWritten;
        public uint Size;
        public nint Secret;
        public uint Persist, AttributeCount;
        public nint Attributes, Alias;
        public string UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredRead(string target, uint type, uint flags, out nint credential);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredWrite(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint credential);
}
