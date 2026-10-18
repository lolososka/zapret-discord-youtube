using System.Text.Json;
using ZapretGui.Core;

namespace ZapretGui.Smoke;

/// <summary>Pure fake DNS transactions and binary-message validation; never inspects or writes live DNS.</summary>
internal static class PrivacyDnsSmoke
{
    private const string AdapterId = "773914ca-571a-49f6-a372-e1707e9375cb";

    /// <summary>Optional, explicitly requested diagnostic: read-only, no network queries or writes.</summary>
    internal static async Task InspectReadOnlyAsync()
    {
        using var controller = PrivacyDnsController.CreateDefault();
        var status = await controller.InspectAsync();
        Console.WriteLine($"Read-only Windows DNS inspection: supported={status.Supported}, state={status.State}, " +
            $"eligible={status.CanApply}, verified={status.ConfigurationVerified}, owned={status.Owned}, " +
            $"activeAdapters={status.Adapters.Count(a => a.Active)}, activePhysical={status.Adapters.Count(a => a.Active && a.Physical)}. " +
            "No provider request, DNS mutation or private network output.");
    }

    internal static async Task<int> RunAsync()
    {
        int checks = 0;
        void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            checks++;
        }

        var backend = new FakeBackend();
        var store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
        {
            var ready = await controller.InspectAsync();
            Check(ready.CanApply && ready.State == PrivacyDnsState.Ready && !ready.ConfigurationVerified && !ready.Owned,
                "Read-only inspection must not invent an owned encrypted state.");
            Check(backend.Writes == 0 && backend.Probes == 0 && store.Saves == 0,
                "Inspection must never save state, query a provider or mutate live settings.");
            var before = Clone(backend.Current);
            var enabled = await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare);
            Check(enabled.Success && enabled.Status.ConfigurationVerified && enabled.Status.Owned && enabled.Status.CanRestore,
                "A verified complete owned configuration must expose explicit restoration.");
            Check(enabled.Status.Provider == PrivacyDnsProvider.Cloudflare && ready.Provider is null,
                "Only the authenticated own journal may populate the selected provider after restart.");
            Check(backend.Probes == 1 && store.Saves == 2 && backend.Writes == 6 && store.Snapshot is { Completed: true },
                "The write-ahead journal must precede all four DoH and both family writes.");
            Check(backend.Current.DohSettings.All(d => d.AutoUpgrade && !d.AllowFallbackToUdp),
                "Every selected resolver address must be upgraded with plaintext fallback disabled.");
            Check(enabled.Status.Message.Contains("приложения могут", StringComparison.Ordinal) &&
                enabled.Message.Contains("перехват трафика не выполнялся", StringComparison.Ordinal),
                "Configuration/provider checks must not claim that every application's DNS traffic is encrypted.");
            int alreadyWrites = backend.Writes;
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Quad9)).Success && backend.Writes == alreadyWrites,
                "A second enable may not replace the original ownership backup.");
            var restored = await controller.RestoreAsync();
            Check(restored.Success && store.Snapshot is null && !restored.Status.Owned,
                "A successful verified restoration must clear only its own journal.");
            Check(backend.Current.Adapters[0].IPv4.Automatic &&
                !backend.Current.Adapters[0].IPv6.Automatic &&
                backend.Current.Adapters[0].IPv6.StaticServers.SequenceEqual(new[] { "2001:db8::53" }) &&
                backend.Current.Adapters[0].IPv4.SameAssignment(before.Adapters[0].IPv4),
                "Mixed DHCP IPv4 and static IPv6 must be restored independently, never cross-family reset.");
            Check(backend.Current.DohSettings.Length == 0,
                "Resolver definitions introduced by the app must be removed on restoration.");
        }

        foreach (var scenario in new[]
        {
            Baseline() with { Supported = false },
            Baseline() with { Administrator = false },
            Baseline() with { ManagedNetwork = true },
            Baseline() with { Conflicts = ["NRPT policy"] },
            Baseline() with { Adapters = [Baseline().Adapters[0], Baseline().Adapters[0] with { Id = Guid.NewGuid().ToString() }] },
            Baseline() with { Adapters = [Baseline().Adapters[0] with { Physical = false }] },
            Baseline() with { Adapters = [Baseline().Adapters[0] with { ConflictingConfiguration = true }] },
            Baseline() with { Adapters = [Baseline().Adapters[0] with { IPv4 = Baseline().Adapters[0].IPv4 with { SourceKnown = false } }] },
        })
        {
            backend = new FakeBackend { Current = scenario };
            store = new FakeStore();
            using var controller = new PrivacyDnsController(backend, store);
            Check(!(await controller.InspectAsync()).CanApply && !(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success,
                "Unsupported, managed, conflicting, unknown-source and ambiguous adapter configurations must fail closed.");
            Check(backend.Writes == 0 && backend.Probes == 0 && store.Saves == 0,
                "Safety rejection must occur before provider contact, persistence and network mutation.");
        }

        backend = new FakeBackend();
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
        {
            Check(!(await controller.EnableAsync("not-a-guid'; Stop-Computer", PrivacyDnsProvider.Cloudflare)).Success && backend.Writes == 0 && backend.Probes == 0,
                "Adapter IDs must be validated as data before any operation.");
            Check(!(await controller.EnableAsync(Guid.NewGuid().ToString(), PrivacyDnsProvider.Cloudflare)).Success && backend.Writes == 0,
                "An inactive/stale/unselected adapter must never be changed.");
            Check(!(await controller.EnableAsync(AdapterId, (PrivacyDnsProvider)99)).Success && backend.Writes == 0,
                "Unknown provider selections must not become user-provided URLs or commands.");
        }

        backend = new FakeBackend { ProbeOk = false };
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success && backend.Writes == 0 && store.Saves == 0,
                "A failed real-query preflight must not alter DNS or create a backup.");
        backend = new FakeBackend();
        store = new FakeStore { FailSave = true };
        using (var controller = new PrivacyDnsController(backend, store))
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success && backend.Writes == 0,
                "Protected backup failure must prevent the first system write.");

        foreach (int failedWrite in new[] { 1, 3, 5, 6 })
        {
            backend = new FakeBackend { FailOnceAt = failedWrite };
            store = new FakeStore();
            var before = Clone(backend.Current);
            using var controller = new PrivacyDnsController(backend, store);
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Quad9)).Success && store.Snapshot is null,
                "A partially applied transaction must roll back and clear state only after verification.");
            Check(backend.Current.Adapters[0].IPv4.SameAssignment(before.Adapters[0].IPv4) &&
                backend.Current.Adapters[0].IPv6.SameAssignment(before.Adapters[0].IPv6) && backend.Current.DohSettings.Length == 0,
                "Rollback must preserve exact original DNS source and resolver definitions.");
        }
        backend = new FakeBackend { FailOnceAt = 6, PartialFamilyFailure = true };
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success && store.Snapshot is null &&
                backend.Current.Adapters[0].IPv6.StaticServers.SequenceEqual(new[] { "2001:db8::53" }),
                "The journal must recover an interrupted family-specific resolver-list prefix.");
        backend = new FakeBackend { FailFrom = 3 };
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
        {
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success && store.Snapshot is not null,
                "Failed rollback must retain the recovery journal, never silently forget ownership.");
            backend.FailFrom = 0;
            Check((await controller.InspectAsync()).State == PrivacyDnsState.RecoveryRequired && (await controller.RestoreAsync()).Success && store.Snapshot is null,
                "An incomplete persisted operation must remain explicitly recoverable after restart.");
        }
        using (var cancel = new CancellationTokenSource())
        {
            backend = new FakeBackend { AfterFirstWrite = cancel.Cancel };
            store = new FakeStore();
            using var controller = new PrivacyDnsController(backend, store);
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Quad9, cancel.Token)).Success &&
                store.Snapshot is null && backend.Current.DohSettings.Length == 0 && backend.Current.Adapters[0].IPv4.Automatic,
                "Cancellation after the first write must roll back using a fresh bounded recovery token.");
        }

        // Existing built-in global entries are snapshotted, not deleted or silently changed forever.
        var builtIn = new PrivacyDnsDohSetting { ServerAddress = "1.1.1.1", Template = "https://cloudflare-dns.com/dns-query",
            AutoUpgrade = false, AllowFallbackToUdp = true };
        backend = new FakeBackend { Current = Baseline() with { DohSettings = [builtIn] } };
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
        {
            Check((await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success &&
                backend.Current.DohSettings.Single(d => d.ServerAddress == "1.1.1.1").AutoUpgrade,
                "Default built-in mappings must be upgraded to strict mode and journaled.");
            Check((await controller.RestoreAsync()).Success && backend.Current.DohSettings.Length == 1 && builtIn.SameConfiguration(backend.Current.DohSettings[0]),
                "Restoration must return existing DoH flags exactly, not remove a pre-existing definition.");
        }
        backend = new FakeBackend { Current = Baseline() with { DohSettings = [builtIn with { Template = "https://custom.example/dns-query" }] } };
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success && backend.Writes == 0 && backend.Probes == 0,
                "An existing custom DoH template for a provider IP must not be overwritten.");

        var otherAdapter = Baseline().Adapters[0] with { Id = Guid.NewGuid().ToString(), Name = "Disconnected Ethernet", Active = false,
            IPv4 = Baseline().Adapters[0].IPv4 with { Automatic = false, StaticServers = ["1.1.1.1"], EffectiveServers = ["1.1.1.1"] } };
        backend = new FakeBackend { Current = Baseline() with { Adapters = [Baseline().Adapters[0], otherAdapter] } };
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
            Check(!(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success && backend.Writes == 0 && backend.Probes == 0 && store.Saves == 0,
                "Even a disconnected foreign adapter using a resolver must block global DoH flag changes.");
        var strictBuiltIns = PrivacyDnsProviderSettings.Get(PrivacyDnsProvider.Cloudflare).IPv4.Concat(
            PrivacyDnsProviderSettings.Get(PrivacyDnsProvider.Cloudflare).IPv6).Select(server => new PrivacyDnsDohSetting
            { ServerAddress = server, Template = "https://cloudflare-dns.com/dns-query", AutoUpgrade = true, AllowFallbackToUdp = false }).ToArray();
        backend = new FakeBackend { Current = Baseline() with { Adapters = [Baseline().Adapters[0], otherAdapter], DohSettings = strictBuiltIns } };
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
        {
            Check((await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success && backend.Writes == 2 && backend.Current.Adapters.Length == 2,
                "Already-strict shared definitions must remain untouched; only the selected adapter is assigned.");
            Check((await controller.RestoreAsync()).Success && backend.Current.DohSettings.Length == 4 && backend.Current.Adapters.Length == 2,
                "Pre-existing strict shared definitions may not be removed or loosened on restoration.");
        }
        backend = new FakeBackend();
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
        {
            await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare);
            backend.Current = backend.Current with { Adapters = [backend.Current.Adapters[0], otherAdapter] };
            int writes = backend.Writes;
            Check(!(await controller.InspectAsync()).CanRestore && !(await controller.RestoreAsync()).Success && backend.Writes == writes && store.Snapshot is not null,
                "Foreign adoption of an app-created global definition must block all restoration writes.");
            Check(!(await controller.InspectAsync()).ConfigurationVerified,
                "Unsafe ownership changes must not retain a green protected-configuration indicator.");
        }

        // Disabled IPv6 is left alone, not implicitly enabled or claimed protected.
        backend = new FakeBackend { Current = Baseline() with { Adapters = [Baseline().Adapters[0] with
            { IPv6 = Baseline().Adapters[0].IPv6 with { Enabled = false } }] } };
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
            Check((await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Quad9)).Success && backend.Writes == 3 &&
                backend.Current.Adapters[0].IPv6.StaticServers.SequenceEqual(new[] { "2001:db8::53" }),
                "A disabled address-family must not be mutated or counted as applied.");

        foreach (bool changeDoh in new[] { false, true })
        {
            backend = new FakeBackend();
            store = new FakeStore();
            using var controller = new PrivacyDnsController(backend, store);
            await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare);
            if (changeDoh) backend.Current = backend.Current with { DohSettings = backend.Current.DohSettings.Select((d, i) => i == 0 ? d with { AutoUpgrade = false } : d).ToArray() };
            else backend.Current = backend.Current with { Adapters = [backend.Current.Adapters[0] with
                { IPv4 = backend.Current.Adapters[0].IPv4 with { StaticServers = ["8.8.8.8"], EffectiveServers = ["8.8.8.8"] } }] };
            int writes = backend.Writes;
            Check(!(await controller.RestoreAsync()).Success && backend.Writes == writes && store.Snapshot is not null &&
                (await controller.InspectAsync()).State == PrivacyDnsState.Conflict,
                "External changes must block restoration before touching any other owned resource.");
        }
        backend = new FakeBackend();
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
        {
            await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare);
            backend.Current = backend.Current with { Adapters = [backend.Current.Adapters[0], Baseline().Adapters[0] with
                { Id = Guid.NewGuid().ToString(), Name = "VPN", Physical = false }] };
            Check(!(await controller.InspectAsync()).ConfigurationVerified,
                "An active VPN/second adapter appearing later must invalidate the protected-configuration indicator.");
        }
        backend = new FakeBackend();
        store = new FakeStore { Corrupt = true };
        using (var controller = new PrivacyDnsController(backend, store))
            Check(!(await controller.InspectAsync()).CanApply && !(await controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare)).Success && backend.Writes == 0,
                "A corrupt protected backup must not be treated as absent or overwritten.");
        backend = new FakeBackend();
        store = new FakeStore();
        using (var controller = new PrivacyDnsController(backend, store))
        {
            var parallel = await Task.WhenAll(controller.EnableAsync(AdapterId, PrivacyDnsProvider.Cloudflare), controller.EnableAsync(AdapterId, PrivacyDnsProvider.Quad9));
            Check(parallel.Count(r => r.Success) == 1 && backend.Probes == 1 && backend.Writes == 6,
                "Concurrent clicks must serialize around one owned transaction.");
        }

        var query = PrivacyDnsProbe.CreateQuery();
        var answer = query.Concat(new byte[] { 0xC0, 0x0C, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 93, 184, 215, 14 }).ToArray();
        answer[2] = 0x81; answer[3] = 0x80; answer[7] = 1;
        Check(PrivacyDnsProbe.ValidateAnswer(query, answer), "A complete transaction-matched binary DNS A answer must validate.");
        var wrongId = (byte[])answer.Clone(); wrongId[0] ^= 1;
        Check(!PrivacyDnsProbe.ValidateAnswer(query, wrongId), "A foreign DNS transaction ID must be rejected.");
        var nxdomain = (byte[])answer.Clone(); nxdomain[3] = 0x83;
        Check(!PrivacyDnsProbe.ValidateAnswer(query, nxdomain), "NXDOMAIN is not a successful address-resolution preflight.");
        var noAnswer = query.ToArray(); noAnswer[2] = 0x81; noAnswer[3] = 0x80;
        Check(!PrivacyDnsProbe.ValidateAnswer(query, noAnswer), "An HTTP success with no DNS address answer must not become provider success.");
        var badPointer = (byte[])answer.Clone(); badPointer[30] = 0x1D;
        Check(!PrivacyDnsProbe.ValidateAnswer(query, badPointer), "DNS compression loops must be rejected with bounded parsing.");
        Check(!PrivacyDnsProbe.ValidateAnswer(query, answer.AsSpan(0, answer.Length - 1)) &&
            !PrivacyDnsProbe.ValidateAnswer(query, answer.Concat(new byte[] { 0 }).ToArray()),
            "Truncated record payloads and unexplained trailing data must be rejected.");
        Check(!PrivacyDnsProbe.ValidateAnswer(query, new byte[4097]), "Provider response size must remain bounded.");
        return checks;
    }

    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private static PrivacyDnsInspection Baseline() => new()
    {
        Supported = true, Administrator = true,
        Adapters = [new PrivacyDnsAdapterState
        {
            Id = AdapterId, Name = "Ethernet", InterfaceIndex = 12, Active = true, Physical = true,
            IPv4 = new PrivacyDnsFamilyState { Enabled = true, SourceKnown = true, Automatic = true, EffectiveServers = ["192.168.1.1"] },
            IPv6 = new PrivacyDnsFamilyState { IPv6 = true, Enabled = true, SourceKnown = true, Automatic = false,
                StaticServers = ["2001:db8::53"], EffectiveServers = ["2001:db8::53"] },
        }],
    };

    private sealed class FakeStore : IPrivacyDnsStore
    {
        public PrivacyDnsSnapshot? Snapshot { get; private set; }
        public int Saves { get; private set; }
        public bool FailSave { get; init; }
        public bool Corrupt { get; init; }
        public PrivacyDnsSnapshot? Load() => Corrupt ? throw new InvalidOperationException("corrupt DPAPI") : Snapshot is null ? null : Clone(Snapshot);
        public void Save(PrivacyDnsSnapshot snapshot)
        {
            if (FailSave) throw new IOException("synthetic persistence failure");
            Saves++;
            Snapshot = Clone(snapshot);
        }
        public void Clear() => Snapshot = null;
    }

    private sealed class FakeBackend : IPrivacyDnsBackend
    {
        public PrivacyDnsInspection Current { get; set; } = Baseline();
        public int Writes { get; private set; }
        public int Probes { get; private set; }
        public bool ProbeOk { get; init; } = true;
        public int FailOnceAt { get; set; }
        public int FailFrom { get; set; }
        public bool PartialFamilyFailure { get; init; }
        public Action? AfterFirstWrite { get; init; }
        public Task<PrivacyDnsInspection> InspectAsync(CancellationToken ct) { ct.ThrowIfCancellationRequested(); return Task.FromResult(Clone(Current)); }
        public Task<bool> ProbeProviderAsync(PrivacyDnsProviderSettings provider, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); Probes++; return Task.FromResult(ProbeOk); }
        private void BeforeWrite(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Writes++;
            if (Writes == FailOnceAt || FailFrom > 0 && Writes >= FailFrom)
                throw new InvalidOperationException("synthetic DNS mutation failure");
        }
        public Task WriteDohAsync(string adapterId, PrivacyDnsDohSetting? expected, PrivacyDnsDohSetting? desired, CancellationToken ct)
        {
            var address = (expected ?? desired)!.ServerAddress;
            var actual = Current.DohSettings.SingleOrDefault(d => d.ServerAddress == address);
            if (expected is null ? actual is not null : !expected.SameConfiguration(actual))
                throw new InvalidOperationException("synthetic external DoH change");
            BeforeWrite(ct);
            Current = Current with { DohSettings = Current.DohSettings.Where(d => d.ServerAddress != address)
                .Concat(desired is null ? Array.Empty<PrivacyDnsDohSetting>() : new[] { Clone(desired) }).ToArray() };
            if (Writes == 1) AfterFirstWrite?.Invoke();
            return Task.CompletedTask;
        }
        public Task WriteFamilyAsync(string adapterId, PrivacyDnsFamilyState expected, PrivacyDnsFamilyState desired, CancellationToken ct)
        {
            var adapter = Current.Adapters.Single(a => a.Id == adapterId);
            var actual = expected.IPv6 ? adapter.IPv6 : adapter.IPv4;
            if (!actual.SameAssignment(expected)) throw new InvalidOperationException("synthetic external adapter change");
            if (PartialFamilyFailure && Writes + 1 == FailOnceAt)
                SetFamily(desired with { StaticServers = desired.StaticServers.Take(1).ToArray(), EffectiveServers = desired.StaticServers.Take(1).ToArray() });
            BeforeWrite(ct);
            SetFamily(desired);
            return Task.CompletedTask;
        }
        private void SetFamily(PrivacyDnsFamilyState family)
        {
            var adapter = Current.Adapters[0];
            var value = Clone(family);
            Current = Current with { Adapters = Current.Adapters.Select((a, index) => index == 0 ?
                family.IPv6 ? adapter with { IPv6 = value } : adapter with { IPv4 = value } : a).ToArray() };
        }
    }
}
