namespace ZapretGui.Core;

/// <summary>Authenticated DPAPI CurrentUser ownership, outside roaming settings; invalid state never grants ownership.</summary>
public sealed class PrivacyBrowserLocalOwnershipStore : IPrivacyBrowserOwnershipStore
{
    private readonly string _directory;

    public PrivacyBrowserLocalOwnershipStore(string? directory = null)
    {
        if (directory is null)
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local)) throw new IOException("Local user state path is unavailable.");
            directory = Path.Combine(local, "ZapretGUI", "Privacy", "BrowserPolicies");
        }
        _directory = Path.GetFullPath(directory);
    }

    private string FilePath(PrivacyBrowserKind browser)
    {
        if (!Enum.IsDefined(browser)) throw new ArgumentOutOfRangeException(nameof(browser));
        return Path.Combine(_directory, browser.ToString().ToLowerInvariant() + ".state");
    }

    public PrivacyBrowserStoredOwnership Read(PrivacyBrowserKind browser)
    {
        var path = FilePath(browser);
        // Attributes throws on inaccessible paths; do not confuse inaccessible/corrupt state with absence.
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return new(true, null);
        }
        catch (FileNotFoundException) { return new(false, null); }
        catch (DirectoryNotFoundException) { return new(false, null); }
        return new(true, ProtectedLocalState.Load<PrivacyBrowserOwnership>(path));
    }

    public bool Save(PrivacyBrowserKind browser, PrivacyBrowserOwnership ownership)
    {
        try
        {
            // Never replace a previous backup, including an unreadable one.
            if (Read(browser).Exists) return false;
            return ProtectedLocalState.Save(FilePath(browser), ownership);
        }
        catch { return false; }
    }

    public bool Delete(PrivacyBrowserKind browser, string expectedOwnerToken)
    {
        try
        {
            var path = FilePath(browser);
            // Re-verify both directory ownership boundaries and the exact protected state before deletion.
            // A changed, corrupt or redirected backup is retained even after a successful registry restore.
            for (var parent = new DirectoryInfo(_directory); parent is not null; parent = parent.Parent)
            {
                if (parent.Exists && (parent.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            }
            var current = Read(browser);
            if (!current.Exists) return true;
            if (current.Value is null || current.Value.Browser != browser || current.Value.OwnerToken != expectedOwnerToken)
                return false;
            File.Delete(path);
            return !File.Exists(path);
        }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return true; }
        catch { return false; }
    }
}
