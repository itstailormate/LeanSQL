using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace LeanSQL.Services;

/// <summary>
/// Saves favourite passwords in Windows Credential Manager (generic credentials).
/// Windows encrypts them for the current user. They are never in our own files.
/// </summary>
public static class CredentialStore
{
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);

    [DllImport("advapi32.dll", EntryPoint = "CredEnumerateW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredEnumerate(string filter, int flags, out int count, out IntPtr credentials);

    private static readonly string Prefix = DataLocation.Current.PasswordPrefix;
    private const int NotFound = 1168; // ERROR_NOT_FOUND: no entry agrees with the filter

    private static string Target(Guid id) => $"{Prefix}{id:D}";

    /// <summary>True only for an entry that <see cref="Save"/> made. The app must never delete the entry of a different program.</summary>
    internal static bool IsOurs(string? target) =>
        target != null && target.StartsWith(Prefix, StringComparison.Ordinal) && Guid.TryParseExact(target[Prefix.Length..], "D", out _);

    public static void Save(Guid id, string userName, string password)
    {
        var bytes = Encoding.Unicode.GetBytes(password);
        var blob = Marshal.AllocHGlobal(Math.Max(1, bytes.Length));
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var cred = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = Target(id),
                Comment = "LeanSQL saved connection",
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = userName
            };
            if (!CredWrite(ref cred, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    public static string? Load(Guid id)
    {
        if (!CredRead(Target(id), CredTypeGeneric, 0, out var ptr))
            return null;
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(ptr);
            if (cred.CredentialBlobSize == 0 || cred.CredentialBlob == IntPtr.Zero) return "";
            return Marshal.PtrToStringUni(cred.CredentialBlob, cred.CredentialBlobSize / 2);
        }
        finally
        {
            CredFree(ptr);
        }
    }

    public static void Delete(Guid id) => CredDelete(Target(id), CredTypeGeneric, 0);

    /// <summary>The number of saved passwords, also of those without a favourite. 0 if Windows cannot read the list.</summary>
    public static int Count()
    {
        try { return Targets().Count; }
        catch (Win32Exception) { return 0; }
    }

    /// <summary>Deletes all passwords that LeanSQL saved, also those without a favourite. One that fails does not stop the others.</summary>
    /// <exception cref="Win32Exception">Windows cannot read the list or delete an entry.</exception>
    public static void DeleteAll()
    {
        var error = 0;
        foreach (var target in Targets())
            if (!CredDelete(target, CredTypeGeneric, 0))
                error = Marshal.GetLastWin32Error();
        if (error != 0) throw new Win32Exception(error);
    }

    private static List<string> Targets()
    {
        if (!CredEnumerate(Prefix + "*", 0, out var count, out var list))
        {
            var error = Marshal.GetLastWin32Error();
            return error == NotFound ? new List<string>() : throw new Win32Exception(error);
        }
        try
        {
            return Enumerable.Range(0, count)
                .Select(i => Marshal.PtrToStructure<Credential>(Marshal.ReadIntPtr(list, i * IntPtr.Size)))
                .Where(c => c.Type == CredTypeGeneric && IsOurs(c.TargetName))
                .Select(c => c.TargetName).ToList();
        }
        finally
        {
            CredFree(list);
        }
    }
}
