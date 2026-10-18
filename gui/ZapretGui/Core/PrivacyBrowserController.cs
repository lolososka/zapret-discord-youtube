namespace ZapretGui.Core;

public enum PrivacyBrowserKind { Chrome, Edge, Firefox }
public enum PrivacyBrowserConfigurationState { Unsupported, Available, Configured, ExternallyManaged, Conflict, Error }

/// <summary>Configured means only that our owned registry policy is present, never that traffic was tested.</summary>
public sealed record PrivacyBrowserStatus(
    PrivacyBrowserKind Kind,
    string BrowserName,
    string PolicyName,
    string PolicyPageUri,
    PrivacyBrowserConfigurationState State,
    bool Supported,
    bool ConfiguredByApplication,
    bool ExternallyManaged,
    bool CanApply,
    bool CanRestore,
    bool RequiresRestart,
    string Detail);

public sealed record PrivacyBrowserResult(bool Success, bool Changed, string Message, PrivacyBrowserStatus Status);

/// <summary>Only REG_SZ is writable. No preferences, flags, extensions or firewall rules are changed.</summary>
public sealed record PrivacyBrowserRegistryValue(string Value, bool IsString = true);

public sealed record PrivacyBrowserProbe(
    bool ReadSucceeded,
    bool Installed,
    bool PolicySupported,
    bool ExternallyManaged,
    bool HasOtherPolicies,
    PrivacyBrowserRegistryValue? CurrentValue,
    string? OwnerToken,
    string Detail);

/// <summary>Production implementations must recheck the complete expected probe immediately before mutation.</summary>
public interface IPrivacyBrowserPolicyBackend
{
    PrivacyBrowserProbe Read(PrivacyBrowserKind browser);
    void Write(PrivacyBrowserKind browser, PrivacyBrowserProbe expected,
        PrivacyBrowserRegistryValue? value, string? ownerToken);
}

public sealed class PrivacyBrowserOwnership
{
    public int SchemaVersion { get; set; } = 1;
    public PrivacyBrowserKind Browser { get; set; }
    public string PolicyName { get; set; } = string.Empty;
    public string OwnerToken { get; set; } = string.Empty;
    public PrivacyBrowserRegistryValue? OriginalValue { get; set; }
    public PrivacyBrowserRegistryValue InstalledValue { get; set; } = new(PrivacyBrowserController.PolicyValue);
}

public sealed record PrivacyBrowserStoredOwnership(bool Exists, PrivacyBrowserOwnership? Value);

public interface IPrivacyBrowserOwnershipStore
{
    PrivacyBrowserStoredOwnership Read(PrivacyBrowserKind browser);
    bool Save(PrivacyBrowserKind browser, PrivacyBrowserOwnership ownership);
    bool Delete(PrivacyBrowserKind browser, string expectedOwnerToken);
}

/// <summary>
/// No method runs at application startup except read-only inspection. Apply and Restore require
/// a fresh explicit confirmation. Foreign policies are never overwritten, even if their value matches ours.
/// </summary>
public sealed class PrivacyBrowserController
{
    public const string PolicyValue = "disable_non_proxied_udp";
    public const string ConsentNotice = "Будет добавлена встроенная политика Chrome для ограничения WebRTC. " +
        "Браузер может показать «Управляется организацией». Требуется перезапуск браузера; звонки могут не работать. " +
        "Это не VPN и не проверка отсутствия утечек. Продолжить?";
    private readonly IPrivacyBrowserPolicyBackend _backend;
    private readonly IPrivacyBrowserOwnershipStore _store;
    private readonly object _sync = new();

    public PrivacyBrowserController(IPrivacyBrowserPolicyBackend backend, IPrivacyBrowserOwnershipStore store)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public static PrivacyBrowserController CreateDefault() =>
        new(new PrivacyBrowserWindowsBackend(), new PrivacyBrowserLocalOwnershipStore());

    public IReadOnlyList<PrivacyBrowserStatus> InspectAll() =>
        Enum.GetValues<PrivacyBrowserKind>().Select(Inspect).ToArray();

    public PrivacyBrowserStatus Inspect(PrivacyBrowserKind browser)
    {
        lock (_sync)
        {
            try { return Inspect(browser, _backend.Read(browser), _store.Read(browser)); }
            catch { return MakeStatus(browser, PrivacyBrowserConfigurationState.Error, false, false, false, false, false,
                "Не удалось проверить версию, управление браузером или сохранённый снимок. Изменения заблокированы."); }
        }
    }

    public PrivacyBrowserResult Apply(PrivacyBrowserKind browser, bool userConsented)
    {
        lock (_sync)
        {
            if (!userConsented)
                return Result(browser, false, false, "Нужно явное подтверждение пользователя.");
            try
            {
                var probe = _backend.Read(browser);
                var stored = _store.Read(browser);
                var status = Inspect(browser, probe, stored);
                if (!status.CanApply)
                    return new(false, false, status.Detail, status);

                // Refusing every existing policy ensures an original foreign REG_SZ/other type is never touched.
                var ownership = new PrivacyBrowserOwnership
                {
                    Browser = browser,
                    PolicyName = PolicyName(browser),
                    OwnerToken = Guid.NewGuid().ToString("N"),
                    OriginalValue = probe.CurrentValue,
                };
                if (!_store.Save(browser, ownership))
                    return Result(browser, false, false, "Не удалось надёжно сохранить защищённый снимок. Политика не изменена.");
                var persisted = _store.Read(browser);
                if (!persisted.Exists || !ValidOwnership(browser, persisted.Value) || persisted.Value!.OwnerToken != ownership.OwnerToken)
                    return Result(browser, false, false, "Защищённый снимок не удалось проверить после сохранения. Политика не изменена.");

                // Persist before mutation, and retain the snapshot on any uncertain partial failure.
                _backend.Write(browser, probe, ownership.InstalledValue, ownership.OwnerToken);
                var after = Inspect(browser);
                if (!after.ConfiguredByApplication)
                    return new(false, true, "Запись не подтверждена: изменения или управление извне. Снимок сохранён.", after);
                return new(true, true, "Политика настроена. Требуется перезапуск браузера. Трафик и отсутствие утечек не проверялись.", after);
            }
            catch
            {
                return Result(browser, false, false,
                    "Изменение не завершено: нет доступа или настройки изменились извне. Снимок сохранён для безопасного восстановления.");
            }
        }
    }

    public PrivacyBrowserResult Restore(PrivacyBrowserKind browser, bool userConsented)
    {
        lock (_sync)
        {
            if (!userConsented)
                return Result(browser, false, false, "Нужно явное подтверждение пользователя.");
            try
            {
                var probe = _backend.Read(browser);
                var stored = _store.Read(browser);
                var status = Inspect(browser, probe, stored);
                if (!status.CanRestore || stored.Value is null)
                    return new(false, false, status.Detail, status);
                var original = stored.Value.OriginalValue;
                var changed = probe.CurrentValue != original || probe.OwnerToken is not null;
                if (changed)
                    _backend.Write(browser, probe, original, null);
                var restored = _backend.Read(browser);
                if (!restored.ReadSucceeded || restored.CurrentValue != original || restored.OwnerToken is not null ||
                    restored.ExternallyManaged || restored.HasOtherPolicies)
                    return Result(browser, false, changed, "Восстановление не подтверждено. Снимок сохранён; чужие настройки не удаляются.");
                if (!_store.Delete(browser, stored.Value.OwnerToken))
                    return Result(browser, false, changed, "Исходное значение восстановлено, но защищённый снимок не удалён. Повторите восстановление.");
                var after = Inspect(browser);
                return new(true, changed, "Исходная настройка восстановлена. Требуется перезапуск браузера.", after);
            }
            catch
            {
                return Result(browser, false, false,
                    "Восстановление остановлено: нет доступа или настройка изменена извне. Снимок и чужие настройки сохранены.");
            }
        }
    }

    private PrivacyBrowserStatus Inspect(PrivacyBrowserKind browser, PrivacyBrowserProbe probe, PrivacyBrowserStoredOwnership stored)
    {
        if (!probe.ReadSucceeded)
            return MakeStatus(browser, PrivacyBrowserConfigurationState.Error, false, false, false, false, false, probe.Detail);
        if (probe.ExternallyManaged || probe.HasOtherPolicies)
            return MakeStatus(browser, PrivacyBrowserConfigurationState.ExternallyManaged, probe.PolicySupported, false, true, false, false,
                "Обнаружено внешнее управление или другие политики браузера. Изменения заблокированы. " + probe.Detail);
        if ((stored.Exists && !ValidOwnership(browser, stored.Value)) || (!stored.Exists && stored.Value is not null))
            return MakeStatus(browser, PrivacyBrowserConfigurationState.Conflict, probe.PolicySupported, false, false, false, false,
                "Защищённый снимок повреждён или не принадлежит этой настройке. Изменения заблокированы.");

        if (stored.Value is { } ownership)
        {
            var hasOurToken = string.Equals(probe.OwnerToken, ownership.OwnerToken, StringComparison.Ordinal);
            if (hasOurToken && probe.CurrentValue == ownership.InstalledValue)
                return MakeStatus(browser, PrivacyBrowserConfigurationState.Configured, probe.PolicySupported, true, false, false, true,
                    "Проверены версия браузера, HKCU REG_SZ и защищённый снимок; в проверенных источниках нет внешних политик. " +
                    "Политика настроена; Требуется перезапуск браузера. Трафик и принятие политики браузером не проверялись. " + probe.Detail);
            if (probe.CurrentValue == ownership.OriginalValue && (hasOurToken || probe.OwnerToken is null))
                return MakeStatus(browser, PrivacyBrowserConfigurationState.Conflict, probe.PolicySupported, false, false, false, true,
                    "Остался снимок незавершённого изменения. Можно безопасно завершить восстановление.");
            return MakeStatus(browser, PrivacyBrowserConfigurationState.Conflict, probe.PolicySupported, false, true, false, false,
                "Настройка или метка владельца изменена извне. Ничего не будет перезаписано или удалено.");
        }

        if (probe.CurrentValue is not null || probe.OwnerToken is not null)
            return MakeStatus(browser, PrivacyBrowserConfigurationState.ExternallyManaged, probe.PolicySupported, false, true, false, false,
                "Уже есть политика или неизвестная метка владельца. Даже совпадающее значение не принадлежит приложению.");
        if (!probe.Installed || !probe.PolicySupported)
            return MakeStatus(browser, PrivacyBrowserConfigurationState.Unsupported, false, false, false, false, false, probe.Detail);
        return MakeStatus(browser, PrivacyBrowserConfigurationState.Available, true, false, false, true, false,
            "Можно настроить встроенную политику после подтверждения. " + probe.Detail);
    }

    private static bool ValidOwnership(PrivacyBrowserKind browser, PrivacyBrowserOwnership? ownership) =>
        ownership is not null && ownership.SchemaVersion == 1 && ownership.Browser == browser &&
        ownership.PolicyName == PolicyName(browser) && Guid.TryParseExact(ownership.OwnerToken, "N", out _) &&
        ownership.InstalledValue == new PrivacyBrowserRegistryValue(PolicyValue) && ownership.OriginalValue is null;

    private PrivacyBrowserResult Result(PrivacyBrowserKind browser, bool success, bool changed, string message) =>
        new(success, changed, message, Inspect(browser));

    public static string PolicyName(PrivacyBrowserKind browser) => browser switch
    {
        PrivacyBrowserKind.Chrome => "WebRtcIPHandling",
        PrivacyBrowserKind.Edge => "WebRtcLocalhostIpHandling",
        _ => string.Empty,
    };

    private static PrivacyBrowserStatus MakeStatus(PrivacyBrowserKind browser, PrivacyBrowserConfigurationState state,
        bool supported, bool configured, bool managed, bool canApply, bool canRestore, string detail) =>
        new(browser, browser switch { PrivacyBrowserKind.Chrome => "Google Chrome", PrivacyBrowserKind.Edge => "Microsoft Edge", _ => "Firefox" },
            PolicyName(browser), browser == PrivacyBrowserKind.Chrome ? "chrome://policy" : browser == PrivacyBrowserKind.Edge ? "edge://policy" : string.Empty,
            state, supported, configured, managed, canApply, canRestore, configured, detail);
}
