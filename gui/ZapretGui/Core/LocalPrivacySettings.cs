namespace ZapretGui.Core;

/// <summary>Persistent journal preference, serialized with every journal disk write.</summary>
public sealed class LocalPrivacySettings : ObservableObject
{
    private static readonly Lazy<LocalPrivacySettings> LazyInstance = new(() => new LocalPrivacySettings(DefaultPath));
    public static LocalPrivacySettings Instance => LazyInstance.Value;

    private readonly object _gate = new();
    private readonly string _path;
    private bool _persistLogs = true;
    private string? _errorMessage;
    private long _revision;

    private static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ZapretGUI", "local-privacy.dat");

    /// <summary>Explicit path also enables isolated tests without evaluating the live default path.</summary>
    public LocalPrivacySettings(string path)
    {
        _path = Path.GetFullPath(path);
        var loaded = ProtectedLocalState.Load<JournalPreference>(_path);
        if (loaded is { Version: 1 }) _persistLogs = loaded.PersistLogs;
        else if (PreferenceMayExist(_path))
        {
            // An unreadable saved preference must not unexpectedly turn logging back on.
            _persistLogs = false;
            _errorMessage = "Не удалось прочитать настройку журнала. Запись на диск выключена; примените настройку снова.";
        }
    }

    public bool PersistLogs { get { lock (_gate) return _persistLogs; } }

    private static bool PreferenceMayExist(string path)
    {
        try { File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch { return true; } // Access denied is not evidence that an OFF preference is absent.
    }
    public string? ErrorMessage { get { lock (_gate) return _errorMessage; } }
    public string StatusText => PersistLogs
        ? "Журнал сохраняется локально. Отправка данных не выполняется."
        : "Журнал остаётся только в памяти до закрытия приложения. Старые файлы не удаляются.";
    public event EventHandler? Changed;

    /// <summary>Disabling is immediate even if persistence fails. Enabling requires a successful save.</summary>
    public bool ApplyPersistLogs(bool persistLogs)
    {
        bool saved;
        lock (_gate)
        {
            if (!persistLogs && _persistLogs) { _persistLogs = false; _revision++; }
            saved = ProtectedLocalState.Save(_path, new JournalPreference { PersistLogs = persistLogs });
            if (saved)
            {
                if (_persistLogs != persistLogs) { _persistLogs = persistLogs; _revision++; }
                _errorMessage = null;
            }
            else
                _errorMessage = persistLogs
                    ? (_persistLogs ? "Не удалось сохранить настройку журнала; текущий режим записи не изменён."
                        : "Не удалось сохранить настройку. Запись журнала не включена.")
                    : "Запись выключена для этой сессии, но настройку не удалось сохранить для следующего запуска.";
        }
        RaiseMany(nameof(PersistLogs), nameof(ErrorMessage), nameof(StatusText));
        Changed?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    /// <summary>Held through the append/flush. After disabling returns, no pending write can pass this gate.</summary>
    public bool TryWriteLog(Action write)
    {
        ArgumentNullException.ThrowIfNull(write);
        lock (_gate)
        {
            if (!_persistLogs) return false;
            write();
            return true;
        }
    }

    internal long JournalRevision { get { lock (_gate) return _revision; } }

    internal T WithJournalPolicy<T>(Func<bool, T> operation, long? capturedRevision = null)
    {
        lock (_gate)
            return operation(_persistLogs && (capturedRevision is null || capturedRevision == _revision));
    }

    public sealed class JournalPreference
    {
        public int Version { get; set; } = 1;
        public bool PersistLogs { get; set; } = true;
    }
}
