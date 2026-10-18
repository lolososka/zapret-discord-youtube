using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace ZapretGui.Core;

/// <summary>
/// Windows CurrentUser DPAPI state. No plaintext fallback, machine-wide key, or
/// extra package. Missing and unreadable files are never rewritten by Load.
/// </summary>
public static class ProtectedLocalState
{
    public const int MaxFileBytes = 1024 * 1024;
    private static readonly byte[] Header = Encoding.ASCII.GetBytes("ZCC-DPAPI-1\n");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ZapretControlCenter.LocalPrivacy.v1");
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };
    private static readonly object FileGate = new();

    public static bool Save<T>(string path, T value)
    {
        byte[]? plaintext = null;
        try
        {
            if (value is null) return false;
            plaintext = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
            if (!TryProtect(plaintext, out var protectedBytes)) return false;
            var contents = new byte[Header.Length + protectedBytes.Length];
            Header.CopyTo(contents, 0);
            protectedBytes.CopyTo(contents, Header.Length);
            return TryWriteAtomic(path, contents);
        }
        catch { return false; }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static T? Load<T>(string path) where T : class
    {
        byte[]? plaintext = null;
        try
        {
            if (!TryRead(path, out var contents) ||
                contents.Length <= Header.Length ||
                !contents.AsSpan(0, Header.Length).SequenceEqual(Header)) return null;
            if (!TryUnprotect(contents.AsSpan(Header.Length).ToArray(), out plaintext)) return null;
            return JsonSerializer.Deserialize<T>(plaintext, JsonOptions);
        }
        catch { return null; }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static bool TryProtectString(string value, out string protectedValue)
    {
        protectedValue = string.Empty;
        byte[]? plaintext = null;
        try
        {
            plaintext = Encoding.UTF8.GetBytes(value);
            if (!TryProtect(plaintext, out var bytes)) return false;
            protectedValue = Convert.ToBase64String(bytes);
            return true;
        }
        catch { return false; }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    public static bool TryUnprotectString(string value, out string? plaintextValue)
    {
        plaintextValue = null;
        byte[]? plaintext = null;
        try
        {
            if (value.Length > MaxFileBytes ||
                !TryUnprotect(Convert.FromBase64String(value), out plaintext)) return false;
            plaintextValue = new UTF8Encoding(false, true).GetString(plaintext);
            return true;
        }
        catch { return false; }
        finally
        {
            if (plaintext is not null) CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    /// <summary>Only non-secret JSON or already encrypted data may use this primitive.</summary>
    public static bool TryWriteAtomic(string path, byte[] contents)
    {
        string? temporary = null;
        try
        {
            if (contents.Length > MaxFileBytes || !OperatingSystem.IsWindows()) return false;
            lock (FileGate)
            {
                var full = Path.GetFullPath(path);
                var directory = Path.GetDirectoryName(full);
                if (string.IsNullOrWhiteSpace(directory)) return false;
                RejectReparseAncestors(directory);
                if (!Directory.Exists(directory))
                {
                    // Apply the restriction at creation, not after writing secrets.
                    new DirectoryInfo(directory).Create(BuildDirectorySecurity());
                }
                RejectReparseAncestors(directory);
                if (File.Exists(full)) RejectReparse(new FileInfo(full));

                temporary = Path.Combine(directory, "." + Path.GetFileName(full) + ".tmp-" + Guid.NewGuid().ToString("N"));
                using (var output = new FileInfo(temporary).Create(
                           FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None,
                           4096, FileOptions.WriteThrough, BuildFileSecurity()))
                {
                    output.Write(contents);
                    output.Flush(flushToDisk: true);
                }

                if (File.Exists(full))
                {
                    // Replace preserves the old destination ACL. Tighten it BEFORE
                    // publication, so no newly committed secret is exposed by it.
                    new FileInfo(full).SetAccessControl(BuildFileSecurity());
                    File.Replace(temporary, full, destinationBackupFileName: null);
                }
                else File.Move(temporary, full);
                temporary = null;
                return true;
            }
        }
        catch { return false; }
        finally
        {
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch { /* Remove only our exact uncommitted temporary file. */ }
            }
        }
    }

    public static bool TryRead(string path, out byte[] contents)
    {
        contents = Array.Empty<byte>();
        try
        {
            var full = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(full);
            if (string.IsNullOrWhiteSpace(directory) || !File.Exists(full)) return false;
            RejectReparseAncestors(directory);
            var info = new FileInfo(full);
            RejectReparse(info);
            if (info.Length > MaxFileBytes) return false;
            using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > MaxFileBytes) return false;
            contents = new byte[checked((int)input.Length)];
            input.ReadExactly(contents);
            return true;
        }
        catch { return false; }
    }

    private static FileSecurity BuildFileSecurity()
    {
        var security = new FileSecurity();
        var user = CurrentUser();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
        return security;
    }

    private static DirectorySecurity BuildDirectorySecurity()
    {
        var security = new DirectorySecurity();
        var user = CurrentUser();
        security.SetOwner(user);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        security.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        return security;
    }

    private static SecurityIdentifier CurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User ?? throw new UnauthorizedAccessException("Windows user SID unavailable.");
    }

    private static void RejectReparseAncestors(string directory)
    {
        for (var info = new DirectoryInfo(directory); info is not null; info = info.Parent)
        {
            info.Refresh();
            if (info.Exists) RejectReparse(info);
        }
    }

    private static void RejectReparse(FileSystemInfo info)
    {
        info.Refresh();
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked local-state paths are not supported.");
    }

    private static bool TryProtect(byte[] input, out byte[] output)
        => Transform(input, protect: true, out output);

    private static bool TryUnprotect(byte[] input, out byte[] output)
        => Transform(input, protect: false, out output);

    private static bool Transform(byte[] input, bool protect, out byte[] output)
    {
        output = Array.Empty<byte>();
        if (!OperatingSystem.IsWindows() || input.Length == 0 || input.Length > MaxFileBytes) return false;
        var source = default(DataBlob);
        var entropy = default(DataBlob);
        var result = default(DataBlob);
        try
        {
            source = Allocate(input);
            entropy = Allocate(Entropy);
            // UI_FORBIDDEN only: deliberately never CRYPTPROTECT_LOCAL_MACHINE.
            var success = protect
                ? CryptProtectData(ref source, null, ref entropy, IntPtr.Zero, IntPtr.Zero, 1, out result)
                : CryptUnprotectData(ref source, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, 1, out result);
            if (!success || result.Size <= 0 || result.Size > MaxFileBytes || result.Data == IntPtr.Zero) return false;
            output = new byte[result.Size];
            Marshal.Copy(result.Data, output, 0, result.Size);
            return true;
        }
        catch { return false; }
        finally
        {
            ClearAndFree(source, native: false);
            ClearAndFree(entropy, native: false);
            ClearAndFree(result, native: true);
        }
    }

    private static DataBlob Allocate(byte[] bytes)
    {
        var result = new DataBlob { Size = bytes.Length, Data = Marshal.AllocHGlobal(bytes.Length) };
        Marshal.Copy(bytes, 0, result.Data, bytes.Length);
        return result;
    }

    private static void ClearAndFree(DataBlob blob, bool native)
    {
        if (blob.Data == IntPtr.Zero) return;
        for (var i = 0; i < blob.Size; i++) Marshal.WriteByte(blob.Data, i, 0);
        if (native) _ = LocalFree(blob.Data);
        else Marshal.FreeHGlobal(blob.Data);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob input, string? description,
        ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob input, IntPtr description,
        ref DataBlob entropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob output);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
