using System.Net;
using System.Net.Sockets;

namespace ZapretGui.Core;

public enum PrivacyDnsProvider { Cloudflare, Quad9 }
public enum PrivacyDnsState { Unavailable, Ready, Configured, Conflict, RecoveryRequired }

/// <summary>Only built-in, certificate-validated DoH providers; no user-supplied commands or URLs.</summary>
public sealed record PrivacyDnsProviderSettings(
    PrivacyDnsProvider Provider, string Name, string Template, string[] IPv4, string[] IPv6)
{
    public static PrivacyDnsProviderSettings Get(PrivacyDnsProvider provider) => provider switch
    {
        PrivacyDnsProvider.Cloudflare => new(provider, "Cloudflare", "https://cloudflare-dns.com/dns-query",
            ["1.1.1.1", "1.0.0.1"], ["2606:4700:4700::1111", "2606:4700:4700::1001"]),
        PrivacyDnsProvider.Quad9 => new(provider, "Quad9", "https://dns.quad9.net/dns-query",
            ["9.9.9.9", "149.112.112.112"], ["2620:fe::fe", "2620:fe::9"]),
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };
}

public sealed record PrivacyDnsFamilyState
{
    public bool IPv6 { get; init; }
    public bool Enabled { get; init; }
    public bool SourceKnown { get; init; }
    public bool Automatic { get; init; }
    public string[] StaticServers { get; init; } = [];
    public string[] EffectiveServers { get; init; } = [];

    // DHCP's current lease may change. Ownership compares assignment mode and static configuration,
    // never mistakes a new DHCP lease for an app-owned static assignment.
    public bool SameAssignment(PrivacyDnsFamilyState? other) => other is not null &&
        IPv6 == other.IPv6 && Enabled == other.Enabled && SourceKnown && other.SourceKnown &&
        Automatic == other.Automatic && SameServers(StaticServers, other.StaticServers);

    public static bool SameServers(IEnumerable<string> first, IEnumerable<string> second) =>
        first.Select(Canonical).SequenceEqual(second.Select(Canonical), StringComparer.Ordinal);

    internal static string Canonical(string address) => IPAddress.TryParse(address, out var ip) ? ip.ToString() : address;
}

public sealed record PrivacyDnsAdapterState
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public int InterfaceIndex { get; init; }
    public bool Active { get; init; }
    public bool Physical { get; init; }
    public bool ConflictingConfiguration { get; init; }
    public PrivacyDnsFamilyState IPv4 { get; init; } = new();
    public PrivacyDnsFamilyState IPv6 { get; init; } = new() { IPv6 = true };
}

public sealed record PrivacyDnsDohSetting
{
    public string ServerAddress { get; init; } = "";
    public string Template { get; init; } = "";
    public bool AutoUpgrade { get; init; }
    public bool AllowFallbackToUdp { get; init; }

    public bool SameConfiguration(PrivacyDnsDohSetting? other) => other is not null &&
        PrivacyDnsFamilyState.Canonical(ServerAddress) == PrivacyDnsFamilyState.Canonical(other.ServerAddress) &&
        string.Equals(Template, other.Template, StringComparison.Ordinal) &&
        AutoUpgrade == other.AutoUpgrade && AllowFallbackToUdp == other.AllowFallbackToUdp;
}

public sealed record PrivacyDnsInspection
{
    public bool Supported { get; init; }
    public bool Administrator { get; init; }
    public bool ManagedNetwork { get; init; }
    public string[] Conflicts { get; init; } = [];
    public PrivacyDnsAdapterState[] Adapters { get; init; } = [];
    public PrivacyDnsDohSetting[] DohSettings { get; init; } = [];
}

public sealed record PrivacyDnsStatus
{
    public PrivacyDnsState State { get; init; }
    public bool Supported { get; init; }
    public bool CanApply { get; init; }
    public bool CanRestore { get; init; }
    public bool Owned { get; init; }
    /// <summary>The provider recorded by the authenticated own journal, never inferred from foreign DNS.</summary>
    public PrivacyDnsProvider? Provider { get; init; }
    /// <summary>Windows DNS-client settings only. Not a packet-capture or all-application privacy claim.</summary>
    public bool ConfigurationVerified { get; init; }
    public string Message { get; init; } = "Не проверено.";
    public IReadOnlyList<PrivacyDnsAdapterState> Adapters { get; init; } = Array.Empty<PrivacyDnsAdapterState>();
}

public sealed record PrivacyDnsResult(bool Success, string Message, PrivacyDnsStatus Status);

public interface IPrivacyDnsBackend
{
    Task<PrivacyDnsInspection> InspectAsync(CancellationToken ct);
    Task<bool> ProbeProviderAsync(PrivacyDnsProviderSettings provider, CancellationToken ct);
    // Implementations must recheck the expected state immediately before every mutation.
    Task WriteDohAsync(string adapterId, PrivacyDnsDohSetting? expected, PrivacyDnsDohSetting? desired, CancellationToken ct);
    Task WriteFamilyAsync(string adapterId, PrivacyDnsFamilyState expected, PrivacyDnsFamilyState desired, CancellationToken ct);
}

public interface IPrivacyDnsStore
{
    PrivacyDnsSnapshot? Load();
    void Save(PrivacyDnsSnapshot snapshot);
    void Clear();
}

public sealed record PrivacyDnsDohChange(PrivacyDnsDohSetting? Before, PrivacyDnsDohSetting After);
public sealed record PrivacyDnsFamilyChange(PrivacyDnsFamilyState Before, PrivacyDnsFamilyState After);

/// <summary>A protected write-ahead journal, retained on interrupted or externally changed state.</summary>
public sealed record PrivacyDnsSnapshot
{
    public int Schema { get; init; } = 1;
    public string OperationId { get; init; } = "";
    public string AdapterId { get; init; } = "";
    public PrivacyDnsProvider Provider { get; init; }
    public bool Completed { get; init; }
    public PrivacyDnsDohChange[] DohChanges { get; init; } = [];
    public PrivacyDnsFamilyChange[] FamilyChanges { get; init; } = [];
}

/// <summary>
/// Explicit-click-only strict Windows DNS-client configuration. Inspection never mutates the network
/// or probes external servers. Managed, VPN, multi-adapter and conflicting configurations fail closed.
/// </summary>
public sealed class PrivacyDnsController : IDisposable
{
    private readonly IPrivacyDnsBackend _backend;
    private readonly IPrivacyDnsStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PrivacyDnsController(IPrivacyDnsBackend backend, IPrivacyDnsStore store)
    {
        _backend = backend;
        _store = store;
    }

    public static PrivacyDnsController CreateDefault() => new(new PrivacyDnsWindowsBackend(),
        new PrivacyDnsProtectedStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ZapretGUI", "privacy-dns.dpapi.json")));

    public async Task<PrivacyDnsStatus> InspectAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await InspectCoreAsync(ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<PrivacyDnsResult> EnableAsync(string adapterId, PrivacyDnsProvider provider,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        PrivacyDnsSnapshot? journal = null;
        try
        {
            var settings = PrivacyDnsProviderSettings.Get(provider);
            var current = await _backend.InspectAsync(ct).ConfigureAwait(false);
            var saved = LoadValid();
            if (saved is not null)
                return await ResultAsync(false, "Сначала восстановите сохранённые настройки DNS.", ct).ConfigureAwait(false);
            var reason = UnsafeReason(current);
            if (reason is not null)
                return await ResultAsync(false, reason, ct).ConfigureAwait(false);
            var adapter = current.Adapters.Single(a => a.Active);
            if (!Guid.TryParse(adapterId, out var requested) || !Guid.TryParse(adapter.Id, out var actual) || requested != actual)
                return await ResultAsync(false, "Выбранный адаптер уже не является единственным активным физическим адаптером.", ct).ConfigureAwait(false);

            journal = CreateJournal(adapter, settings, current);
            if (SharedDefinitions(journal, current))
                return await ResultAsync(false, "Эти глобальные DoH-настройки уже используются другим адаптером. Изменение заблокировано; DNS не изменён.", ct).ConfigureAwait(false);
            // A real binary DNS answer over HTTPS, with certificate validation and direct-IP bootstrap.
            // This checks provider reachability, not whether Windows/apps use encrypted DNS.
            if (!await _backend.ProbeProviderAsync(settings, ct).ConfigureAwait(false))
                return await ResultAsync(false, "Провайдер не ответил на DNS-запрос по HTTPS. Настройки не изменены.", ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            _store.Save(journal); // Must succeed before the first system write.
            foreach (var change in journal.DohChanges)
            {
                var fresh = await _backend.InspectAsync(ct).ConfigureAwait(false);
                if (UnsafeReason(fresh) is not null || SharedDefinitions(journal, fresh))
                    throw new InvalidOperationException("Конфигурация сети изменилась перед применением DoH.");
                if (!SameDoh(change.Before, change.After))
                    await _backend.WriteDohAsync(journal.AdapterId, change.Before, change.After, ct).ConfigureAwait(false);
            }
            foreach (var change in journal.FamilyChanges)
            {
                if (UnsafeReason(await _backend.InspectAsync(ct).ConfigureAwait(false)) is not null)
                    throw new InvalidOperationException("Конфигурация сети изменилась перед назначением DNS.");
                await _backend.WriteFamilyAsync(journal.AdapterId, change.Before, change.After, ct).ConfigureAwait(false);
            }
            var verified = await _backend.InspectAsync(ct).ConfigureAwait(false);
            if (UnsafeReason(verified) is not null || !FullyApplied(journal, verified))
                throw new InvalidOperationException("Windows не подтвердил строгие настройки DNS для всех включённых семейств адресов.");
            journal = journal with { Completed = true };
            _store.Save(journal);
            return await ResultAsync(true,
                $"{settings.Name}: Windows DNS-client настроен на DoH без fallback. DNS-ответ провайдера по HTTPS получен; перехват трафика не выполнялся.", ct).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // If persistence failed before any write, there is nothing to roll back. A valid existing
            // journal is the only authority to touch current system state.
            bool recovered = false;
            try
            {
                var saved = LoadValid();
                if (journal is not null && saved?.OperationId == journal.OperationId)
                    recovered = await RestoreJournalAsync(saved, CancellationToken.None).ConfigureAwait(false);
            }
            catch { /* Retain the protected journal for explicit recovery. */ }
            string message = exception is OperationCanceledException ? "Операция DNS отменена." : "Не удалось применить строгий DoH.";
            message += recovered ? " Исходные настройки восстановлены." : " Проверьте состояние; при наличии сохранённой операции используйте восстановление.";
            return await ResultAsync(false, message, CancellationToken.None).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<PrivacyDnsResult> RestoreAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var saved = LoadValid();
            if (saved is null)
                return await ResultAsync(false, "Нет принадлежащей приложению резервной копии DNS.", ct).ConfigureAwait(false);
            if (!await RestoreJournalAsync(saved, ct).ConfigureAwait(false))
                return await ResultAsync(false,
                    "DNS изменён вне приложения или адаптер недоступен. Чужие настройки не перезаписаны; резервная копия сохранена.", ct).ConfigureAwait(false);
            return await ResultAsync(true, "Исходные настройки DNS восстановлены отдельно для IPv4 и IPv6.", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return await ResultAsync(false, "Восстановление отменено; резервная копия сохранена.", CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            return await ResultAsync(false, "Не удалось восстановить DNS; защищённая резервная копия сохранена.", CancellationToken.None).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<PrivacyDnsStatus> InspectCoreAsync(CancellationToken ct)
    {
        try
        {
            var current = await _backend.InspectAsync(ct).ConfigureAwait(false);
            var saved = LoadValid();
            string? unsafeReason = UnsafeReason(current);
            if (saved is not null)
            {
                bool restorable = CanRecover(saved, current);
                bool configured = restorable && saved.Completed && unsafeReason is null && FullyApplied(saved, current);
                return new PrivacyDnsStatus
                {
                    State = configured ? PrivacyDnsState.Configured : restorable ? PrivacyDnsState.RecoveryRequired : PrivacyDnsState.Conflict,
                    Supported = current.Supported, Owned = true, Provider = saved.Provider, CanRestore = current.Administrator && restorable,
                    ConfigurationVerified = configured, Adapters = current.Adapters,
                    Message = configured ? "Проверена конфигурация Windows DNS-client: DoH, без plaintext fallback. Это не проверка всего трафика; приложения могут использовать свой DNS."
                        : !restorable ? "Настройки отличаются от сохранённых приложением. Автовосстановление заблокировано; чужие изменения не перезаписываются."
                        : unsafeReason ?? "Сохранена незавершённая операция DNS. Доступно безопасное восстановление.",
                };
            }
            return new PrivacyDnsStatus
            {
                State = !current.Supported ? PrivacyDnsState.Unavailable : unsafeReason is null ? PrivacyDnsState.Ready : PrivacyDnsState.Conflict,
                Supported = current.Supported, CanApply = unsafeReason is null, Adapters = current.Adapters,
                Message = unsafeReason ?? "Готово: один активный физический адаптер. До включения настройки DNS не меняются.",
            };
        }
        catch (OperationCanceledException) { throw; }
        catch
        {
            return new PrivacyDnsStatus { State = PrivacyDnsState.Unavailable,
                Message = "Не удалось достоверно прочитать DNS или защищённую резервную копию. Изменения заблокированы." };
        }
    }

    private async Task<PrivacyDnsResult> ResultAsync(bool success, string message, CancellationToken ct) =>
        new(success, message, await InspectCoreAsync(ct).ConfigureAwait(false));

    private PrivacyDnsSnapshot? LoadValid()
    {
        var saved = _store.Load();
        if (saved is not null && !ValidJournal(saved))
            throw new InvalidOperationException("Недостоверная резервная копия DNS.");
        return saved;
    }

    private static string? UnsafeReason(PrivacyDnsInspection current)
    {
        if (!current.Supported) return "Строгий системный DoH поддерживается только в Windows 11 с модулем DnsClient DoH. В Windows 10 настройки не меняются.";
        if (!current.Administrator) return "Для изменения системного DNS запустите приложение от администратора.";
        if (current.ManagedNetwork) return "Обнаружена доменная/управляемая сеть или NRPT. Автоматическое изменение DNS заблокировано.";
        if (current.Conflicts.Any(c => c.Contains("global encryption/DDR", StringComparison.Ordinal)))
            return "В Windows явно заданы глобальные настройки DoH/DDR, которые могут отключать шифрование. Приложение не переписывает их; изменение DNS заблокировано.";
        if (current.Conflicts.Length != 0) return "Обнаружена конфликтующая политика DNS/DoH; автоматическое изменение заблокировано.";
        var active = current.Adapters.Where(a => a.Active).ToArray();
        if (active.Length != 1 || !active[0].Physical)
            return "Нужен ровно один активный физический Ethernet/Wi-Fi адаптер без активного VPN/виртуального адаптера.";
        var adapter = active[0];
        if (!Guid.TryParse(adapter.Id, out _) || adapter.ConflictingConfiguration)
            return "У адаптера есть профильные/индивидуальные настройки DNS или DNS-суффикс. Автоматическое изменение заблокировано.";
        if (!adapter.IPv4.Enabled && !adapter.IPv6.Enabled ||
            new[] { adapter.IPv4, adapter.IPv6 }.Any(f => f.Enabled && !ValidFamily(f)))
            return "Не удалось достоверно определить режим DNS для IPv4/IPv6. Изменения заблокированы.";
        return null;
    }

    private static PrivacyDnsSnapshot CreateJournal(PrivacyDnsAdapterState adapter,
        PrivacyDnsProviderSettings provider, PrivacyDnsInspection current)
    {
        var families = new[] { adapter.IPv4, adapter.IPv6 }.Where(f => f.Enabled).Select(f =>
        {
            var servers = f.IPv6 ? provider.IPv6 : provider.IPv4;
            return new PrivacyDnsFamilyChange(f, f with { Automatic = false, StaticServers = servers, EffectiveServers = servers });
        }).ToArray();
        var doh = families.SelectMany(f => f.After.StaticServers).Select(address =>
        {
            var before = current.DohSettings.SingleOrDefault(d =>
                PrivacyDnsFamilyState.Canonical(d.ServerAddress) == PrivacyDnsFamilyState.Canonical(address));
            if (before is not null && !string.Equals(before.Template, provider.Template, StringComparison.Ordinal))
                throw new InvalidOperationException("DNS провайдера уже имеет чужой DoH-шаблон.");
            var after = new PrivacyDnsDohSetting { ServerAddress = address, Template = provider.Template,
                AutoUpgrade = true, AllowFallbackToUdp = false };
            return new PrivacyDnsDohChange(before, after);
        }).ToArray();
        return new PrivacyDnsSnapshot { OperationId = Guid.NewGuid().ToString("D"), AdapterId = adapter.Id,
            Provider = provider.Provider, DohChanges = doh, FamilyChanges = families };
    }

    private static bool FullyApplied(PrivacyDnsSnapshot saved, PrivacyDnsInspection current)
    {
        var adapter = current.Adapters.SingleOrDefault(a => a.Id.Equals(saved.AdapterId, StringComparison.OrdinalIgnoreCase));
        if (adapter is null) return false;
        return saved.FamilyChanges.All(change =>
        {
            var family = change.After.IPv6 ? adapter.IPv6 : adapter.IPv4;
            return family.SameAssignment(change.After) && PrivacyDnsFamilyState.SameServers(family.EffectiveServers, change.After.StaticServers);
        }) && saved.DohChanges.All(change => change.After.SameConfiguration(FindDoh(current, change.After.ServerAddress)));
    }

    private static PrivacyDnsDohSetting? FindDoh(PrivacyDnsInspection inspection, string address) =>
        inspection.DohSettings.SingleOrDefault(d =>
            PrivacyDnsFamilyState.Canonical(d.ServerAddress) == PrivacyDnsFamilyState.Canonical(address));

    private static bool SameDoh(PrivacyDnsDohSetting? first, PrivacyDnsDohSetting? second) =>
        first is null ? second is null : first.SameConfiguration(second);

    private static bool UsesServer(PrivacyDnsAdapterState adapter, string server) =>
        new[] { adapter.IPv4, adapter.IPv6 }.Any(f => f.StaticServers.Concat(f.EffectiveServers).Any(s =>
            PrivacyDnsFamilyState.Canonical(s) == PrivacyDnsFamilyState.Canonical(server)));

    private static bool SharedDefinitions(PrivacyDnsSnapshot saved, PrivacyDnsInspection current) =>
        saved.DohChanges.Where(change => !SameDoh(change.Before, change.After)).Any(change =>
            current.Adapters.Where(a => !a.Id.Equals(saved.AdapterId, StringComparison.OrdinalIgnoreCase))
                .Any(a => UsesServer(a, change.After.ServerAddress)));

    private static bool RecoverableFamily(PrivacyDnsFamilyState current, PrivacyDnsFamilyChange change, bool completed)
    {
        if (completed) return current.SameAssignment(change.After);
        if (current.SameAssignment(change.Before) || current.SameAssignment(change.After)) return true;
        // netsh writes a static list one address at a time. Journal every possible prefix before
        // writing so a crash mid-list can be recovered, without accepting unrelated addresses.
        foreach (var target in new[] { change.Before, change.After }.Where(f => !f.Automatic))
            for (int length = 1; length < target.StaticServers.Length; length++)
                if (current.SameAssignment(target with { StaticServers = target.StaticServers.Take(length).ToArray() })) return true;
        return false;
    }

    private static bool CanRecover(PrivacyDnsSnapshot saved, PrivacyDnsInspection current)
    {
        if (!current.Supported) return false;
        var adapter = current.Adapters.SingleOrDefault(a => a.Id.Equals(saved.AdapterId, StringComparison.OrdinalIgnoreCase));
        return adapter is not null && saved.FamilyChanges.All(change =>
            RecoverableFamily(change.After.IPv6 ? adapter.IPv6 : adapter.IPv4, change, saved.Completed)) &&
            saved.DohChanges.All(change =>
            {
                var actual = FindDoh(current, change.After.ServerAddress);
                bool matches = SameDoh(actual, change.After) || !saved.Completed && SameDoh(actual, change.Before);
                bool foreignUse = !SameDoh(actual, change.Before) && current.Adapters
                    .Where(a => !a.Id.Equals(saved.AdapterId, StringComparison.OrdinalIgnoreCase))
                    .Any(a => UsesServer(a, change.After.ServerAddress));
                return matches && !foreignUse;
            });
    }

    private async Task<bool> RestoreJournalAsync(PrivacyDnsSnapshot saved, CancellationToken ct)
    {
        var current = await _backend.InspectAsync(ct).ConfigureAwait(false);
        if (!current.Administrator || !CanRecover(saved, current)) return false;
        // Permit recovery from a crash during restoration as well as during initial application.
        saved = saved with { Completed = false };
        _store.Save(saved);
        foreach (var change in Enumerable.Reverse(saved.FamilyChanges))
        {
            current = await _backend.InspectAsync(ct).ConfigureAwait(false);
            if (!CanRecover(saved, current)) return false;
            var adapter = current.Adapters.Single(a => a.Id.Equals(saved.AdapterId, StringComparison.OrdinalIgnoreCase));
            var actual = change.After.IPv6 ? adapter.IPv6 : adapter.IPv4;
            if (!actual.SameAssignment(change.Before))
                await _backend.WriteFamilyAsync(saved.AdapterId, actual, change.Before, ct).ConfigureAwait(false);
        }
        foreach (var change in Enumerable.Reverse(saved.DohChanges))
        {
            current = await _backend.InspectAsync(ct).ConfigureAwait(false);
            if (!CanRecover(saved, current)) return false;
            var actual = FindDoh(current, change.After.ServerAddress);
            if (!SameDoh(actual, change.Before))
            {
                // Do not loosen/remove global settings now used by another adapter, even if that
                // adapter appeared after application. Leave a recoverable journal instead.
                if (current.Adapters.Where(a => !a.Id.Equals(saved.AdapterId, StringComparison.OrdinalIgnoreCase))
                    .Any(a => UsesServer(a, change.After.ServerAddress))) return false;
                await _backend.WriteDohAsync(saved.AdapterId, actual, change.Before, ct).ConfigureAwait(false);
            }
        }
        current = await _backend.InspectAsync(ct).ConfigureAwait(false);
        var restoredAdapter = current.Adapters.Single(a => a.Id.Equals(saved.AdapterId, StringComparison.OrdinalIgnoreCase));
        if (!saved.FamilyChanges.All(change => (change.Before.IPv6 ? restoredAdapter.IPv6 : restoredAdapter.IPv4).SameAssignment(change.Before)) ||
            !saved.DohChanges.All(change => SameDoh(FindDoh(current, change.After.ServerAddress), change.Before))) return false;
        _store.Clear();
        return true;
    }

    private static bool ValidFamily(PrivacyDnsFamilyState family) => family.SourceKnown &&
        family.StaticServers is { Length: <= 8 } && family.EffectiveServers is { Length: <= 16 } &&
        (family.Automatic ? family.StaticServers.Length == 0 : family.StaticServers.Length > 0) &&
        family.StaticServers.Concat(family.EffectiveServers).All(address => IPAddress.TryParse(address, out var ip) &&
            ip.AddressFamily == (family.IPv6 ? AddressFamily.InterNetworkV6 : AddressFamily.InterNetwork));

    private static bool ValidJournal(PrivacyDnsSnapshot saved)
    {
        if (saved.Schema != 1 || !Guid.TryParse(saved.OperationId, out _) || !Guid.TryParse(saved.AdapterId, out _) ||
            !Enum.IsDefined(saved.Provider) || saved.FamilyChanges is not { Length: >= 1 and <= 2 } ||
            saved.DohChanges is not { Length: >= 2 and <= 4 }) return false;
        var provider = PrivacyDnsProviderSettings.Get(saved.Provider);
        if (saved.FamilyChanges.Select(c => c.After.IPv6).Distinct().Count() != saved.FamilyChanges.Length) return false;
        foreach (var change in saved.FamilyChanges)
            if (!ValidFamily(change.Before) || !ValidFamily(change.After) || !change.Before.Enabled || !change.After.Enabled ||
                change.Before.IPv6 != change.After.IPv6 || change.After.Automatic ||
                !PrivacyDnsFamilyState.SameServers(change.After.StaticServers, change.After.IPv6 ? provider.IPv6 : provider.IPv4)) return false;
        var expected = saved.FamilyChanges.SelectMany(c => c.After.StaticServers).Order(StringComparer.Ordinal).ToArray();
        if (!expected.SequenceEqual(saved.DohChanges.Select(c => c.After.ServerAddress).Order(StringComparer.Ordinal))) return false;
        return saved.DohChanges.All(c => c.After.AutoUpgrade && !c.After.AllowFallbackToUdp && c.After.Template == provider.Template &&
            (c.Before is null || PrivacyDnsFamilyState.Canonical(c.Before.ServerAddress) ==
                PrivacyDnsFamilyState.Canonical(c.After.ServerAddress) && c.Before.Template == provider.Template));
    }

    public void Dispose() => _gate.Dispose();
}

/// <summary>Per-user authenticated DPAPI state; corruption is not treated as an absent backup.</summary>
public sealed class PrivacyDnsProtectedStore(string path) : IPrivacyDnsStore
{
    public PrivacyDnsSnapshot? Load()
    {
        try { File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        return ProtectedLocalState.Load<PrivacyDnsSnapshot>(path) ??
            throw new InvalidOperationException("Защищённая резервная копия DNS не читается.");
    }

    public void Save(PrivacyDnsSnapshot snapshot)
    {
        if (!ProtectedLocalState.Save(path, snapshot))
            throw new IOException("Не удалось безопасно сохранить исходные настройки DNS.");
    }

    public void Clear() => File.Delete(path);
}
