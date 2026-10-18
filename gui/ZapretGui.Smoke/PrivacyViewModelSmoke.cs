using System.Text.Json;
using ZapretGui.Core;

namespace ZapretGui.Smoke;

/// <summary>Fake-only page lifecycle/actions; no production controller, singleton, network, registry or clipboard.</summary>
internal static class PrivacyViewModelSmoke
{
    internal static async Task<int> RunAsync()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
            checks++;
        }

        var temporaryParent = Path.GetFullPath(Path.GetTempPath());
        var temporaryRoot = Path.Combine(temporaryParent, "zapret-privacy-page-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporaryRoot);
        try
        {
            using (var fixture = new Fixture(Path.Combine(temporaryRoot, "readonly", "journal.dat")))
            {
                var vm = fixture.ViewModel;
                Check(fixture.Dns.Reads == 0 && fixture.Browser.Reads == 0 && fixture.SecretReads == 0 &&
                    fixture.Confirmations == 0 && fixture.NoMutations,
                    "Constructing the privacy page must not inspect, probe, write or prompt.");
                Check(!Directory.Exists(Path.GetDirectoryName(fixture.LocalPath)) && !vm.CanEnableDns && !vm.CanEnableBrowser,
                    "Opening the page must not create protected files or enable unverified configuration actions.");
                await vm.RefreshAsync();
                Check(vm.CanEnableDns && vm.CanEnableBrowser && vm.CanSelectProvider && !vm.CanRestoreDns && !vm.CanRestoreBrowser,
                    "Read-only inspection may enable only fake-supported eligible actions.");
                Check(fixture.Dns.Reads == 1 && fixture.Browser.Reads == 1 && fixture.SecretReads == 1 &&
                    fixture.NoMutations && !Directory.Exists(Path.GetDirectoryName(fixture.LocalPath)),
                    "Refresh must read status without provider traffic, ownership persistence or local file creation.");
                Check(vm.SecretText == "Test-only protected secret status" && vm.PersistLogs,
                    "Secret status must come from the injected callback and journal preference from the isolated path.");

                fixture.Consent = false;
                await ExecuteAndWaitAsync(vm.EnableDnsCommand);
                await ExecuteAndWaitAsync(vm.EnableBrowserCommand);
                Check(fixture.Confirmations == 2 && fixture.NoMutations && !File.Exists(fixture.LocalPath),
                    "Denied explicit DNS/browser confirmation must prevent every backend and backup write.");
                Check(!vm.IsBusy && vm.CanEnableDns && vm.CanEnableBrowser,
                    "Declined confirmation must leave the page idle and eligible for a later explicit action.");

                vm.SelectedProviderIndex = 1;
                Check(vm.SelectedProviderIndex == 1, "An idle eligible page must allow its built-in provider selection.");
                vm.SetOperationsBlocked(true);
                Check(!vm.CanSelectProvider && !AnyActionEnabled(vm),
                    "Update/shutdown freeze must disable configuration, restore, refresh, journal and copy actions.");
                var reads = fixture.TotalReads;
                vm.SelectedProviderIndex = 0;
                await vm.RefreshAsync(); // Public API must itself guard; not just a disabled button.
                await ExecuteAllAsync(vm);
                Check(fixture.TotalReads == reads && fixture.Confirmations == 2 && fixture.NoMutations &&
                    vm.SelectedProviderIndex == 1 && !File.Exists(fixture.LocalPath),
                    "Frozen direct calls must not inspect, confirm, copy, alter provider or save preferences.");
                vm.SetOperationsBlocked(false);
                Check(vm.CanEnableDns && vm.CanEnableBrowser && vm.CanSelectProvider && vm.RefreshCommand.CanExecute(null),
                    "Thaw must restore original inspected eligibility rather than leaving controls disabled.");
                vm.CopyPolicyCommand.Execute(null);
                Check(fixture.Copies == 1 && fixture.LastCopied == "chrome://policy",
                    "The policy action must only copy the documented address using its injected callback.");
                vm.Dispose();
                vm.SetOperationsBlocked(false); // A thaw may not resurrect a disposed page.
                reads = fixture.TotalReads;
                var confirmations = fixture.Confirmations;
                await vm.RefreshAsync();
                await ExecuteAllAsync(vm);
                vm.SelectedProviderIndex = 0;
                Check(!AnyActionEnabled(vm) && !vm.CanSelectProvider && fixture.TotalReads == reads &&
                    fixture.Confirmations == confirmations && fixture.Copies == 1 && !File.Exists(fixture.LocalPath),
                    "Disposal must block future direct actions, refresh and clipboard work even after thaw.");
            }

            using (var fixture = new Fixture(Path.Combine(temporaryRoot, "busy-read", "journal.dat")))
            {
                fixture.Dns.InspectionGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var vm = fixture.ViewModel;
                var refresh = vm.RefreshAsync();
                Check(vm.IsBusy && !AnyActionEnabled(vm) && !vm.CanSelectProvider,
                    "A pending read-only refresh must synchronously lock all competing page actions.");
                await vm.RefreshAsync();
                await ExecuteAllAsync(vm);
                Check(fixture.Dns.Reads == 1 && fixture.Confirmations == 0 && fixture.NoMutations,
                    "A second direct refresh or competing command while busy must not start another read or mutation.");
                vm.SetOperationsBlocked(true);
                fixture.Dns.InspectionGate.SetResult(true);
                await refresh.WaitAsync(TimeSpan.FromSeconds(5));
                Check(!vm.IsBusy && !AnyActionEnabled(vm) && fixture.NoMutations,
                    "Completion of an in-flight inspection must preserve a later update/shutdown freeze.");
                vm.SetOperationsBlocked(false);
                Check(vm.CanEnableDns && vm.CanEnableBrowser && vm.RefreshCommand.CanExecute(null),
                    "Thaw after completed inspection must restore checked actions.");
            }

            using (var fixture = new Fixture(Path.Combine(temporaryRoot, "apply", "journal.dat")))
            {
                var vm = fixture.ViewModel;
                await vm.RefreshAsync();
                vm.SelectedProviderIndex = 1;
                fixture.Dns.ProbeGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
                vm.EnableDnsCommand.Execute(null);
                await WaitUntilAsync(() => fixture.Dns.Probes == 1);
                Check(vm.IsBusy && fixture.Confirmations == 1 && fixture.Dns.Writes == 0 && fixture.DnsStore.Saves == 0,
                    "Explicit DNS apply must remain busy during fake provider preflight and not write before it succeeds.");
                var reads = fixture.TotalReads;
                await vm.RefreshAsync();
                await ExecuteAllAsync(vm);
                vm.SelectedProviderIndex = 0;
                Check(fixture.TotalReads == reads && fixture.Confirmations == 1 && fixture.Dns.Probes == 1 &&
                    fixture.NoWrites && vm.SelectedProviderIndex == 1,
                    "Pending apply must reject refresh, another apply, journal changes, copying and provider races.");
                fixture.Dns.ProbeGate.SetResult(true);
                await WaitUntilAsync(() => !vm.EnableDnsCommand.IsRunning);
                Check(!vm.IsBusy && fixture.Dns.LastProvider == PrivacyDnsProvider.Quad9 && fixture.Dns.Writes == 3 &&
                    fixture.DnsStore.Saves == 2 && vm.CanRestoreDns && !vm.CanEnableDns && !vm.CanSelectProvider,
                    "Completed explicit fake apply must show owned configuration, retain its backup and lock provider changes.");
                Check(fixture.Browser.Writes == 0 && fixture.BrowserStore.Saves == 0 && !File.Exists(fixture.LocalPath),
                    "DNS apply must not silently change browser policies or local journal settings.");
                await vm.RefreshAsync();
                Check(fixture.Dns.Probes == 1 && fixture.Dns.Writes == 3 && fixture.DnsStore.Saves == 2 && vm.CanRestoreDns,
                    "Refreshing an owned configuration must still be read-only, without provider re-probes or backup rewrites.");

                // Reopen with a NEW controller over persisted fake ownership. Never reuse a disposed semaphore.
                using (var reopened = new PrivacySettingsViewModel(
                           new PrivacyDnsController(fixture.Dns, fixture.DnsStore),
                           new PrivacyBrowserController(fixture.Browser, fixture.BrowserStore),
                           new LocalPrivacySettings(Path.Combine(temporaryRoot, "reopened", "journal.dat")),
                           _ => throw new InvalidOperationException("Read-only reopen must not prompt."),
                           () => "Test-only protected secret status", _ => { }))
                {
                    bool providerNotified = false;
                    reopened.PropertyChanged += (_, args) =>
                        providerNotified |= args.PropertyName == nameof(PrivacySettingsViewModel.SelectedProviderIndex);
                    Check(reopened.SelectedProviderIndex == 0,
                        "A fresh page must start from its default before inspecting fake persisted ownership.");
                    await reopened.RefreshAsync();
                    Check(reopened.SelectedProviderIndex == 1 && providerNotified && reopened.CanRestoreDns && !reopened.CanSelectProvider,
                        "Reopening an owned Quad9 configuration must read its saved provider and update the locked dropdown binding.");
                    reopened.SelectedProviderIndex = 0;
                    await reopened.RefreshAsync();
                    Check(reopened.SelectedProviderIndex == 1 && fixture.Dns.Probes == 1 && fixture.Dns.Writes == 3 && fixture.DnsStore.Saves == 2,
                        "Repeated owned refresh must preserve Quad9, reject provider edits and never probe or rewrite fake state.");
                }

                fixture.Consent = false;
                await ExecuteAndWaitAsync(vm.RestoreDnsCommand);
                Check(fixture.Dns.Writes == 3 && fixture.DnsStore.Saves == 2 && fixture.DnsStore.Clears == 0 && vm.CanRestoreDns,
                    "Denied DNS restoration must preserve owned fake state and the original backup.");
                fixture.Consent = true;
                await ExecuteAndWaitAsync(vm.RestoreDnsCommand);
                Check(fixture.Dns.Writes == 6 && fixture.DnsStore.Clears == 1 && fixture.DnsStore.Snapshot is null &&
                    vm.CanEnableDns && !vm.CanRestoreDns && vm.CanSelectProvider,
                    "Explicit fake restoration must clear only its own backup and return the page to eligible unconfigured state.");

                await ExecuteAndWaitAsync(vm.EnableBrowserCommand);
                Check(fixture.Browser.Writes == 1 && fixture.BrowserStore.Saves == 1 && vm.CanRestoreBrowser &&
                    !vm.CanEnableBrowser && vm.BrowserLabel.Contains("перезапустите", StringComparison.Ordinal),
                    "Explicit browser apply must expose restart-required configured state, never a verified traffic claim.");
                fixture.Consent = false;
                await ExecuteAndWaitAsync(vm.RestoreBrowserCommand);
                Check(fixture.Browser.Writes == 1 && fixture.BrowserStore.Deletes == 0 && vm.CanRestoreBrowser,
                    "Denied browser restore must leave the owned value and protected backup untouched.");
                fixture.Consent = true;
                await ExecuteAndWaitAsync(vm.RestoreBrowserCommand);
                Check(fixture.Browser.Writes == 2 && fixture.BrowserStore.Deletes == 1 && vm.CanEnableBrowser && !vm.CanRestoreBrowser,
                    "Explicit browser restore must restore original absence and update eligibility.");

                await ExecuteAndWaitAsync(vm.ToggleJournalCommand);
                Check(!vm.PersistLogs && File.Exists(fixture.LocalPath) &&
                    !new LocalPrivacySettings(fixture.LocalPath).PersistLogs,
                    "Journal action must persist only the explicit isolated preference and refresh the page's label.");
                await ExecuteAndWaitAsync(vm.ToggleJournalCommand);
                Check(vm.PersistLogs && new LocalPrivacySettings(fixture.LocalPath).PersistLogs,
                    "Explicit journal re-enable must persist and survive an isolated settings reload.");
                Check(fixture.SecretReads == 2,
                    "Status callback must run only on explicit refresh, not secretly initialize Telegram during mutations.");
            }
        }
        finally
        {
            // Only this test's exact, fresh GUID directory can be removed; never a workspace or live state directory.
            if (Path.GetDirectoryName(temporaryRoot)?.TrimEnd(Path.DirectorySeparatorChar) !=
                temporaryParent.TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(temporaryRoot).StartsWith("zapret-privacy-page-smoke-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe test cleanup path.");
            Directory.Delete(temporaryRoot, recursive: true);
        }
        return checks;
    }

    private static bool AnyActionEnabled(PrivacySettingsViewModel vm) =>
        new[] { vm.RefreshCommand, vm.EnableDnsCommand, vm.RestoreDnsCommand, vm.EnableBrowserCommand,
            vm.RestoreBrowserCommand, vm.ToggleJournalCommand }.Any(command => command.CanExecute(null)) ||
        vm.CopyPolicyCommand.CanExecute(null);

    private static async Task ExecuteAllAsync(PrivacySettingsViewModel vm)
    {
        foreach (var command in new[] { vm.RefreshCommand, vm.EnableDnsCommand, vm.RestoreDnsCommand,
                     vm.EnableBrowserCommand, vm.RestoreBrowserCommand, vm.ToggleJournalCommand })
            await ExecuteAndWaitAsync(command);
        vm.CopyPolicyCommand.Execute(null); // RelayCommand deliberately permits direct calls; VM must guard its action.
    }

    private static async Task ExecuteAndWaitAsync(AsyncRelayCommand command)
    {
        if (command.IsRunning)
        {
            command.Execute(null); // Competing invocation must not wait on or duplicate the existing operation.
            return;
        }
        command.Execute(null);
        await WaitUntilAsync(() => !command.IsRunning);
    }

    private static async Task WaitUntilAsync(Func<bool> complete)
    {
        var deadline = Environment.TickCount64 + 5000;
        while (!complete())
        {
            if (Environment.TickCount64 >= deadline) throw new TimeoutException("Fake privacy page action did not finish.");
            await Task.Delay(10);
        }
    }

    private static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;

    private sealed class Fixture : IDisposable
    {
        public FakeDnsBackend Dns { get; } = new();
        public FakeDnsStore DnsStore { get; } = new();
        public FakeBrowserBackend Browser { get; } = new();
        public FakeBrowserStore BrowserStore { get; } = new();
        public string LocalPath { get; }
        public bool Consent { get; set; } = true;
        public int Confirmations { get; private set; }
        public int SecretReads { get; private set; }
        public int Copies { get; private set; }
        public string? LastCopied { get; private set; }
        public PrivacySettingsViewModel ViewModel { get; }
        public int TotalReads => Dns.Reads + Browser.Reads + SecretReads;
        public bool NoWrites => Dns.Writes == 0 && DnsStore.Saves == 0 && DnsStore.Clears == 0 &&
            Browser.Writes == 0 && BrowserStore.Saves == 0 && BrowserStore.Deletes == 0 && Copies == 0;
        public bool NoMutations => NoWrites && Dns.Probes == 0;

        public Fixture(string localPath)
        {
            LocalPath = localPath;
            ViewModel = new(new PrivacyDnsController(Dns, DnsStore), new PrivacyBrowserController(Browser, BrowserStore),
                new LocalPrivacySettings(localPath), _ => { Confirmations++; return Consent; },
                () => { SecretReads++; return "Test-only protected secret status"; },
                value => { Copies++; LastCopied = value; });
        }

        public void Dispose() => ViewModel.Dispose();
    }

    private sealed class FakeDnsBackend : IPrivacyDnsBackend
    {
        private const string AdapterId = "773914ca-571a-49f6-a372-e1707e9375cb";
        public PrivacyDnsInspection Current { get; private set; } = new()
        {
            Supported = true, Administrator = true,
            Adapters = [new PrivacyDnsAdapterState
            {
                Id = AdapterId, Name = "Fake Ethernet", InterfaceIndex = 12, Active = true, Physical = true,
                IPv4 = new() { Enabled = true, SourceKnown = true, Automatic = true, EffectiveServers = ["192.0.2.1"] },
                IPv6 = new() { IPv6 = true, Enabled = false, SourceKnown = true, Automatic = true },
            }],
        };
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public int Probes { get; private set; }
        public PrivacyDnsProvider? LastProvider { get; private set; }
        public TaskCompletionSource<bool>? InspectionGate { get; set; }
        public TaskCompletionSource<bool>? ProbeGate { get; set; }

        public async Task<PrivacyDnsInspection> InspectAsync(CancellationToken ct)
        {
            Reads++;
            if (InspectionGate is { } gate) await gate.Task.WaitAsync(ct);
            return Clone(Current);
        }

        public async Task<bool> ProbeProviderAsync(PrivacyDnsProviderSettings provider, CancellationToken ct)
        {
            Probes++;
            LastProvider = provider.Provider;
            return ProbeGate is { } gate ? await gate.Task.WaitAsync(ct) : true;
        }

        public Task WriteDohAsync(string adapterId, PrivacyDnsDohSetting? expected, PrivacyDnsDohSetting? desired, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (adapterId != AdapterId) throw new InvalidOperationException("Unexpected fake adapter.");
            var address = (expected ?? desired)!.ServerAddress;
            var current = Current.DohSettings.SingleOrDefault(setting => setting.ServerAddress == address);
            if (expected is null ? current is not null : !expected.SameConfiguration(current))
                throw new InvalidOperationException("Fake DNS compare-and-swap mismatch.");
            Writes++;
            Current = Current with { DohSettings = Current.DohSettings.Where(setting => setting.ServerAddress != address)
                .Concat(desired is null ? [] : new[] { Clone(desired) }).ToArray() };
            return Task.CompletedTask;
        }

        public Task WriteFamilyAsync(string adapterId, PrivacyDnsFamilyState expected, PrivacyDnsFamilyState desired, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var adapter = Current.Adapters.Single(item => item.Id == adapterId);
            var current = expected.IPv6 ? adapter.IPv6 : adapter.IPv4;
            if (!current.SameAssignment(expected)) throw new InvalidOperationException("Fake family compare-and-swap mismatch.");
            Writes++;
            Current = Current with { Adapters = [desired.IPv6 ? adapter with { IPv6 = Clone(desired) } : adapter with { IPv4 = Clone(desired) }] };
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDnsStore : IPrivacyDnsStore
    {
        public PrivacyDnsSnapshot? Snapshot { get; private set; }
        public int Saves { get; private set; }
        public int Clears { get; private set; }
        public PrivacyDnsSnapshot? Load() => Snapshot is null ? null : Clone(Snapshot);
        public void Save(PrivacyDnsSnapshot snapshot) { Saves++; Snapshot = Clone(snapshot); }
        public void Clear() { Clears++; Snapshot = null; }
    }

    private sealed class FakeBrowserBackend : IPrivacyBrowserPolicyBackend
    {
        private PrivacyBrowserProbe _current = new(true, true, true, false, false, null, null, "Fake unmanaged browser.");
        public int Reads { get; private set; }
        public int Writes { get; private set; }
        public PrivacyBrowserProbe Read(PrivacyBrowserKind browser) { Reads++; return _current; }
        public void Write(PrivacyBrowserKind browser, PrivacyBrowserProbe expected, PrivacyBrowserRegistryValue? value, string? ownerToken)
        {
            if (_current != expected) throw new InvalidOperationException("Fake browser compare-and-swap mismatch.");
            Writes++;
            _current = _current with { CurrentValue = value, OwnerToken = ownerToken };
        }
    }

    private sealed class FakeBrowserStore : IPrivacyBrowserOwnershipStore
    {
        private PrivacyBrowserOwnership? _current;
        public int Saves { get; private set; }
        public int Deletes { get; private set; }
        public PrivacyBrowserStoredOwnership Read(PrivacyBrowserKind browser) => new(_current is not null, _current is null ? null : Clone(_current));
        public bool Save(PrivacyBrowserKind browser, PrivacyBrowserOwnership ownership)
        { Saves++; _current = Clone(ownership); return true; }
        public bool Delete(PrivacyBrowserKind browser, string expectedOwnerToken)
        {
            if (_current?.OwnerToken != expectedOwnerToken) return false;
            Deletes++; _current = null; return true;
        }
    }
}
