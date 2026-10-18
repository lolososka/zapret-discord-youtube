using ZapretGui.Core;

namespace ZapretGui.Smoke;

/// <summary>Pure fake registry/ownership tests: never calls CreateDefault, Windows APIs, registry, or a browser.</summary>
internal static class PrivacyBrowserSmoke
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool value, string message)
        {
            checks++;
            if (!value) throw new InvalidOperationException(message);
        }

        (PrivacyBrowserController Controller, FakeBackend Backend, FakeStore Store) Create()
        {
            var backend = new FakeBackend();
            var store = new FakeStore();
            return (new(backend, store), backend, store);
        }

        Check(PrivacyBrowserController.PolicyName(PrivacyBrowserKind.Chrome) == "WebRtcIPHandling" &&
              PrivacyBrowserController.PolicyName(PrivacyBrowserKind.Edge) == "WebRtcLocalhostIpHandling",
            "Chrome and Edge must use different officially documented policy names.");
        Check(PrivacyBrowserWindowsBackend.PolicyPath(PrivacyBrowserKind.Chrome) == @"Software\Policies\Google\Chrome" &&
              PrivacyBrowserWindowsBackend.PolicyPath(PrivacyBrowserKind.Edge) == @"Software\Policies\Microsoft\Edge",
            "Mandatory policies must use the official browser registry paths.");

        var (controller, backend, store) = Create();
        Check(controller.Inspect(PrivacyBrowserKind.Chrome).CanApply && backend.Writes == 0 && store.Saves == 0,
            "Inspect is read-only and does not configure a policy or create a backup.");
        Check(!controller.Apply(PrivacyBrowserKind.Chrome, false).Success && backend.Writes == 0 && store.Saves == 0,
            "No policy or snapshot write is authorized without explicit consent.");
        var applied = controller.Apply(PrivacyBrowserKind.Chrome, true);
        Check(applied.Success && applied.Changed && backend.Writes == 1 && store.Saves == 1,
            "An explicitly consented supported new policy must be applied once.");
        Check(backend.Probe.CurrentValue == new PrivacyBrowserRegistryValue("disable_non_proxied_udp") &&
              store.Stored.Value?.OriginalValue is null && backend.Probe.OwnerToken == store.Stored.Value?.OwnerToken,
            "Snapshot must preserve original absence and own the exact installed REG_SZ via a separate token.");
        Check(applied.Status.ConfiguredByApplication && applied.Status.RequiresRestart && applied.Status.CanRestore &&
              applied.Status.Detail.Contains("Требуется перезапуск браузера", StringComparison.Ordinal) &&
              applied.Status.Detail.Contains("не проверялись", StringComparison.Ordinal),
            "Configured status must explicitly require restart and avoid claiming tested traffic protection.");
        Check(!controller.Apply(PrivacyBrowserKind.Chrome, true).Success && backend.Writes == 1,
            "An already owned setting cannot overwrite its original backup.");
        Check(!controller.Restore(PrivacyBrowserKind.Chrome, false).Success && backend.Writes == 1,
            "Restore also requires an explicit user action.");
        Check(controller.Restore(PrivacyBrowserKind.Chrome, true).Success && backend.Probe.CurrentValue is null &&
              backend.Probe.OwnerToken is null && !store.Stored.Exists && controller.Inspect(PrivacyBrowserKind.Chrome).CanApply,
            "Restore must remove only our value and token, preserving original absence.");

        foreach (var blockedProbe in new[]
                 {
                     FakeBackend.Clean with { ReadSucceeded = false },
                     FakeBackend.Clean with { Installed = false, PolicySupported = false },
                     FakeBackend.Clean with { PolicySupported = false },
                     FakeBackend.Clean with { ExternallyManaged = true },
                     FakeBackend.Clean with { HasOtherPolicies = true },
                     FakeBackend.Clean with { CurrentValue = new(PrivacyBrowserController.PolicyValue) },
                     FakeBackend.Clean with { CurrentValue = new("default") },
                     FakeBackend.Clean with { CurrentValue = new("<non-string>", false) },
                     FakeBackend.Clean with { OwnerToken = Guid.NewGuid().ToString("N") },
                 })
        {
            var item = Create();
            item.Backend.Probe = blockedProbe;
            Check(!item.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success && item.Backend.Writes == 0 && item.Store.Saves == 0,
                "Unknown capabilities, external policies, foreign identical values/types and owners must all fail closed.");
        }

        var failedSave = Create();
        failedSave.Store.SaveSucceeds = false;
        Check(!failedSave.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success && failedSave.Backend.Writes == 0,
            "Protected backup failure must prevent any registry write.");

        var corruptSaved = Create();
        corruptSaved.Store.CorruptOnSave = true;
        Check(!corruptSaved.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success && corruptSaved.Backend.Writes == 0,
            "Unverifiable read-back of a nominally saved snapshot must prevent policy mutation.");

        var corrupt = Create();
        corrupt.Store.Stored = new(true, null);
        Check(!corrupt.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success &&
              !corrupt.Controller.Restore(PrivacyBrowserKind.Chrome, true).Success && corrupt.Backend.Writes == 0,
            "Corrupt/inaccessible ownership must never be interpreted as missing or authorize writes.");

        foreach (var mutation in new Func<PrivacyBrowserProbe, PrivacyBrowserProbe>[]
                 {
                     probe => probe with { CurrentValue = new("default") },
                     probe => probe with { CurrentValue = new("<non-string>", false) },
                     probe => probe with { CurrentValue = null },
                     probe => probe with { OwnerToken = null },
                     probe => probe with { OwnerToken = Guid.NewGuid().ToString("N") },
                     probe => probe with { ExternallyManaged = true },
                     probe => probe with { HasOtherPolicies = true },
                 })
        {
            var item = Create();
            Check(item.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success, "Mutation test setup must apply.");
            item.Backend.Probe = mutation(item.Backend.Probe);
            var writesBefore = item.Backend.Writes;
            var before = item.Backend.Probe;
            var expectedRecovery = before.CurrentValue is null && before.OwnerToken == item.Store.Stored.Value!.OwnerToken;
            var result = item.Controller.Restore(PrivacyBrowserKind.Chrome, true);
            Check(expectedRecovery ? result.Success && item.Backend.Probe.CurrentValue is null :
                !result.Success && item.Backend.Writes == writesBefore && item.Backend.Probe == before && item.Store.Stored.Exists,
                "Changed foreign values/ownership and later machine management must be preserved; interrupted original absence can recover.");
        }

        var beforeWriteRace = Create();
        beforeWriteRace.Backend.ChangeBeforeWrite = true;
        Check(!beforeWriteRace.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success && beforeWriteRace.Backend.Writes == 0 &&
              beforeWriteRace.Backend.Probe.CurrentValue == new PrivacyBrowserRegistryValue("foreign") && beforeWriteRace.Store.Stored.Exists,
            "Backend must compare the expected state again and preserve a racing foreign value.");

        var partial = Create();
        partial.Backend.FailAfterOwner = true;
        Check(!partial.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success && partial.Store.Stored.Exists &&
              partial.Controller.Inspect(PrivacyBrowserKind.Chrome).CanRestore,
            "An interrupted apply must retain a restorable protected snapshot and ownership marker.");
        partial.Backend.FailAfterOwner = false;
        Check(partial.Controller.Restore(PrivacyBrowserKind.Chrome, true).Success && partial.Backend.Probe.OwnerToken is null,
            "An interrupted owned write can safely recover without installing a policy.");

        var failedDelete = Create();
        Check(failedDelete.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success, "Delete failure setup must apply.");
        failedDelete.Store.DeleteSucceeds = false;
        Check(!failedDelete.Controller.Restore(PrivacyBrowserKind.Chrome, true).Success && failedDelete.Store.Stored.Exists &&
              failedDelete.Backend.Probe.CurrentValue is null && failedDelete.Controller.Inspect(PrivacyBrowserKind.Chrome).CanRestore,
            "Failed snapshot deletion must preserve recovery state without reinstalling policy.");
        failedDelete.Store.DeleteSucceeds = true;
        Check(failedDelete.Controller.Restore(PrivacyBrowserKind.Chrome, true).Success && !failedDelete.Store.Stored.Exists,
            "Retry after restored-value cleanup must remove only the retained backup.");

        var changedBackup = Create();
        Check(changedBackup.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success, "Backup race setup must apply.");
        changedBackup.Store.ChangeBeforeDelete = true;
        var previousToken = changedBackup.Store.Stored.Value!.OwnerToken;
        Check(!changedBackup.Controller.Restore(PrivacyBrowserKind.Chrome, true).Success && changedBackup.Store.Stored.Exists &&
              changedBackup.Store.Stored.Value!.OwnerToken != previousToken && changedBackup.Backend.Probe.CurrentValue is null,
            "A protected backup replaced during restore must not be deleted or cause policy reinstallation.");

        var identityMismatch = Create();
        Check(identityMismatch.Controller.Apply(PrivacyBrowserKind.Chrome, true).Success, "Identity mismatch setup must apply.");
        identityMismatch.Store.Stored.Value!.Browser = PrivacyBrowserKind.Edge;
        Check(!identityMismatch.Controller.Restore(PrivacyBrowserKind.Chrome, true).Success && identityMismatch.Backend.Writes == 1,
            "A valid encrypted snapshot for another browser must not grant ownership.");

        var edge = Create();
        edge.Backend.Probe = FakeBackend.Clean with { PolicySupported = false, Detail = "Microsoft-account profile eligibility is unverified." };
        Check(!edge.Controller.Apply(PrivacyBrowserKind.Edge, true).Success && edge.Backend.Writes == 0,
            "An unverified Edge profile restriction must be reported as unsupported, not configured.");
        return checks;
    }

    private sealed class FakeBackend : IPrivacyBrowserPolicyBackend
    {
        public static readonly PrivacyBrowserProbe Clean = new(true, true, true, false, false, null, null, "Fake supported unmanaged browser.");
        public PrivacyBrowserProbe Probe = Clean;
        public int Writes;
        public bool ChangeBeforeWrite;
        public bool FailAfterOwner;
        public PrivacyBrowserProbe Read(PrivacyBrowserKind browser) => Probe;
        public void Write(PrivacyBrowserKind browser, PrivacyBrowserProbe expected, PrivacyBrowserRegistryValue? value, string? ownerToken)
        {
            if (ChangeBeforeWrite) Probe = Probe with { CurrentValue = new("foreign") };
            if (Probe != expected || Probe.ExternallyManaged || Probe.HasOtherPolicies)
                throw new InvalidOperationException("External mutation.");
            Writes++;
            if (ownerToken is not null)
            {
                Probe = Probe with { OwnerToken = ownerToken };
                if (FailAfterOwner) throw new IOException("Fake interruption.");
            }
            Probe = Probe with { CurrentValue = value, OwnerToken = ownerToken };
        }
    }

    private sealed class FakeStore : IPrivacyBrowserOwnershipStore
    {
        public PrivacyBrowserStoredOwnership Stored = new(false, null);
        public int Saves;
        public bool SaveSucceeds = true;
        public bool CorruptOnSave;
        public bool DeleteSucceeds = true;
        public bool ChangeBeforeDelete;
        public PrivacyBrowserStoredOwnership Read(PrivacyBrowserKind browser) => Stored;
        public bool Save(PrivacyBrowserKind browser, PrivacyBrowserOwnership ownership)
        {
            Saves++;
            if (!SaveSucceeds) return false;
            Stored = new(true, CorruptOnSave ? null : ownership);
            return true;
        }
        public bool Delete(PrivacyBrowserKind browser, string expectedOwnerToken)
        {
            if (ChangeBeforeDelete)
                Stored = new(true, new PrivacyBrowserOwnership { Browser = browser, PolicyName = PrivacyBrowserController.PolicyName(browser),
                    OwnerToken = Guid.NewGuid().ToString("N") });
            if (Stored.Value?.OwnerToken != expectedOwnerToken) return false;
            if (!DeleteSucceeds) return false;
            Stored = new(false, null);
            return true;
        }
    }
}
