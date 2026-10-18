using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ZapretGui.Core;

namespace ZapretGui.Smoke;

internal static class LocalPrivacySmoke
{
    public static int Run()
    {
        int checks = 0;
        void Check(bool condition, string message)
        {
            checks++;
            if (!condition) throw new InvalidOperationException(message);
        }

        // All stores use explicit unique temporary paths. Do not evaluate any
        // live singleton, AppPaths.DataDir, real Telegram process, or network API.
        var tempParent = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.Combine(tempParent, "zapret-local-privacy-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var protectedPath = Path.Combine(root, "protected", "backup.dat");
            Check(ProtectedLocalState.Load<ProbeState>(protectedPath) is null &&
                !Directory.Exists(Path.GetDirectoryName(protectedPath)), "Protected state reads must not create files or directories.");
            const string secret = "privacy-smoke-secret-7bad802917e04af0";
            Check(ProtectedLocalState.Save(protectedPath, new ProbeState { Secret = secret, Value = 37 }),
                "CurrentUser DPAPI must persist protected state.");
            Check(ProtectedLocalState.Load<ProbeState>(protectedPath) is { Secret: secret, Value: 37 },
                "DPAPI state must round trip for the same Windows user.");
            Check(!Encoding.UTF8.GetString(File.ReadAllBytes(protectedPath)).Contains(secret, StringComparison.Ordinal),
                "Protected state must contain no plaintext secret.");
            using (var identity = WindowsIdentity.GetCurrent())
            {
                var security = new FileInfo(protectedPath).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
                Check(security.AreAccessRulesProtected && identity.User!.Equals(security.GetOwner(typeof(SecurityIdentifier))),
                    "Protected files must have a current-user owner and disabled inherited access.");
                Check(security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                    .All(rule => rule.AccessControlType != AccessControlType.Allow || rule.IdentityReference.Equals(identity.User)),
                    "Protected file ACLs must not grant another principal access.");
            }
            var committed = File.ReadAllBytes(protectedPath);
            using (var denied = new FileStream(protectedPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(!ProtectedLocalState.Save(protectedPath, new ProbeState { Secret = "new-secret" }),
                    "A locked protected destination must fail instead of writing plaintext or a partial file.");
            Check(File.ReadAllBytes(protectedPath).SequenceEqual(committed), "A failed protected save must preserve existing bytes.");
            Check(!Directory.EnumerateFiles(root, "*.tmp-*", SearchOption.AllDirectories).Any(),
                "Failed protected saves must clean their exact temporary file.");
            var badPath = Path.Combine(root, "bad.dat");
            File.WriteAllText(badPath, "{\"Secret\":\"" + secret + "\"}");
            Check(ProtectedLocalState.Load<ProbeState>(badPath) is null, "Protected state must reject plaintext rather than silently downgrade.");
            var damaged = committed.ToArray();
            damaged[^1] ^= 0x5a;
            File.WriteAllBytes(badPath, damaged);
            Check(ProtectedLocalState.Load<ProbeState>(badPath) is null, "Tampered DPAPI data must fail closed.");

            var telegramPath = Path.Combine(root, "telegram.json");
            string Legacy(string value) => JsonSerializer.Serialize(new
            {
                ExecutablePath = "C:\\isolated-smoke\\TgWsProxy.exe", Secret = value, AutoStartWithBypass = true,
            });
            var legacy = Legacy(secret);
            File.WriteAllText(telegramPath, legacy);
            var telegram = new TelegramSettingsStore(telegramPath);
            Check(telegram.Snapshot.Secret == secret && telegram.Snapshot.AutoStartWithBypass && !telegram.SecretStorageProtected,
                "Legacy Telegram loading must keep the usable secret without prematurely claiming protection.");
            Check(File.ReadAllText(telegramPath) == legacy, "Reading Telegram settings must not rewrite legacy data.");
            using (var denied = new FileStream(telegramPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(!telegram.TryMigrateLegacySecret() && telegram.Snapshot.Secret == secret,
                    "Failed Telegram migration must keep the loaded legacy secret.");
            Check(File.ReadAllText(telegramPath) == legacy, "Failed migration must preserve the old plaintext file byte-for-byte.");
            Check(telegram.TryMigrateLegacySecret() && telegram.SecretStorageProtected, "Migration must report protected only after a successful commit.");
            var migrated = File.ReadAllText(telegramPath);
            using (var document = JsonDocument.Parse(migrated))
            {
                Check(!document.RootElement.TryGetProperty("Secret", out _) &&
                    document.RootElement.GetProperty("SecretEncrypted").GetString() is { Length: > 0 },
                    "Migrated Telegram JSON must remove the old plaintext field and persist encrypted data.");
            }
            Check(!migrated.Contains(secret, StringComparison.Ordinal) &&
                new TelegramSettingsStore(telegramPath).Snapshot.Secret == secret,
                "Telegram encryption must survive reload without leaving plaintext.");
            using (var denied = new FileStream(telegramPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(!telegram.Save(telegram.Snapshot with { Secret = "changed-secret" }, secretChanged: true),
                    "A new secret must not fall back to plaintext on persistence failure.");
            Check(File.ReadAllText(telegramPath) == migrated, "Failed new-secret persistence must retain the committed encrypted settings.");

            File.WriteAllText(telegramPath, "{\"SecretEncrypted\":\"not-valid-base64\",\"AutoStartWithBypass\":false}");
            var unreadable = new TelegramSettingsStore(telegramPath);
            Check(unreadable.Snapshot.Secret is null && !unreadable.SecretStorageProtected && unreadable.ErrorMessage is not null,
                "Unreadable encrypted secrets must be surfaced, not treated as successful protection.");
            Check(unreadable.Save(unreadable.Snapshot with { AutoStartWithBypass = true }) &&
                File.ReadAllText(telegramPath).Contains("not-valid-base64", StringComparison.Ordinal),
                "Metadata edits must not silently erase an inaccessible encrypted secret.");
            Check(unreadable.Save(unreadable.Snapshot with { Secret = secret }, secretChanged: true) &&
                new TelegramSettingsStore(telegramPath).Snapshot.Secret == secret,
                "An explicit new secret may replace an inaccessible secret.");
            Check(unreadable.Save(unreadable.Snapshot with { Secret = null }, secretChanged: true) &&
                new TelegramSettingsStore(telegramPath).Snapshot.Secret is null,
                "An explicit secret removal must survive reload.");
            const string malformedTelegram = "{broken-settings-with-unknown-secret";
            File.WriteAllText(telegramPath, malformedTelegram);
            var malformed = new TelegramSettingsStore(telegramPath);
            Check(!malformed.Save(malformed.Snapshot with { AutoStartWithBypass = true }) &&
                File.ReadAllText(telegramPath) == malformedTelegram,
                "A metadata-only edit must not overwrite an unreadable source file or forget its unknown secret.");

            var preferencePath = Path.Combine(root, "privacy.dat");
            var preference = new LocalPrivacySettings(preferencePath);
            Check(preference.PersistLogs && !File.Exists(preferencePath), "Existing logging behavior must be the default without a startup write.");
            var journalPath = Path.Combine(root, "journal.txt");
            Check(preference.TryWriteLog(() => File.AppendAllText(journalPath, "one\n")), "An enabled journal may write.");
            Check(preference.ApplyPersistLogs(false) && !preference.PersistLogs &&
                !new LocalPrivacySettings(preferencePath).PersistLogs, "The explicit no-journal choice must persist across reloads.");
            var journal = File.ReadAllText(journalPath);
            Parallel.For(0, 32, _ => preference.TryWriteLog(() => File.AppendAllText(journalPath, "must-not-write\n")));
            Check(File.ReadAllText(journalPath) == journal, "Concurrent writes must not pass the disabled journal gate.");
            Check(preference.ApplyPersistLogs(true), "Explicitly enabling logging must save successfully before opening the gate.");

            using var started = new ManualResetEventSlim();
            using var finishWrite = new ManualResetEventSlim();
            var writer = Task.Run(() => preference.TryWriteLog(() =>
            {
                started.Set();
                if (!finishWrite.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Journal race release timed out.");
                File.AppendAllText(journalPath, "last-enabled-line\n");
            }));
            Check(started.Wait(TimeSpan.FromSeconds(5)), "The isolated journal writer must enter its gate.");
            var disable = Task.Run(() => preference.ApplyPersistLogs(false));
            try { Check(!disable.Wait(50), "Disabling must wait for an already-admitted disk write, not leave a continuation behind."); }
            finally { finishWrite.Set(); }
            Check(Task.WaitAll(new Task[] { writer, disable }, TimeSpan.FromSeconds(5)) && disable.Result,
                "The journal writer and disabling action must complete without deadlock.");
            Check(!preference.TryWriteLog(() => throw new InvalidOperationException("Forbidden continuation")),
                "No continuation may write after disabling has completed.");
            using (var denied = new FileStream(preferencePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Check(!preference.ApplyPersistLogs(true) && !preference.PersistLogs && preference.ErrorMessage is not null,
                    "Failed persistence must not enable disk logging.");
            }
            Check(preference.ApplyPersistLogs(true), "The failed-enable test must leave a recoverable preference store.");
            using (var denied = new FileStream(preferencePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                Check(!preference.ApplyPersistLogs(false) && !preference.PersistLogs &&
                    !preference.TryWriteLog(() => throw new InvalidOperationException("Disabled despite persistence failure")),
                    "Disabling must close the runtime gate even if the privacy choice cannot be saved.");
            }
            Check(preference.ApplyPersistLogs(true), "Journal revision tests must begin with enabled logging.");
            var revisionProperty = typeof(LocalPrivacySettings).GetProperty("JournalRevision", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var capturedRevision = (long)revisionProperty.GetValue(preference)!;
            Check(preference.ApplyPersistLogs(false) && preference.ApplyPersistLogs(true),
                "Journal revision tests must toggle OFF and ON explicitly.");
            var policyMethod = typeof(LocalPrivacySettings).GetMethod("WithJournalPolicy", BindingFlags.Instance | BindingFlags.NonPublic)!
                .MakeGenericMethod(typeof(bool));
            Check(!(bool)policyMethod.Invoke(preference, new object[] { new Func<bool, bool>(allowed => allowed), capturedRevision })!,
                "A support snapshot captured before OFF must stay excluded even if logging is later reenabled.");

            // Build the detached support snapshot via reflection, not Capture:
            // never construct AppState, TelegramProxy, or another live singleton.
            var serviceType = typeof(SupportBundleService);
            var snapshotType = serviceType.GetNestedType("Snapshot", BindingFlags.NonPublic)!;
            var logType = serviceType.GetNestedType("LogSnapshot", BindingFlags.NonPublic)!;
            var redactorType = serviceType.GetNestedType("ReportRedactor", BindingFlags.NonPublic)!;
            const string historic = "historic line excluded";
            var logs = Array.CreateInstance(logType, 1);
            logs.SetValue(Activator.CreateInstance(logType, new object[] { DateTime.UtcNow, "Error", historic }), 0);
            var constructor = snapshotType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .OrderByDescending(value => value.GetParameters().Length).First();
            object?[] Arguments(bool excluded) => constructor.GetParameters().Select(parameter =>
                parameter.Name == "JournalExcluded" ? (object)excluded :
                parameter.Name == "Log" ? logs :
                parameter.ParameterType == typeof(string) ? string.Empty :
                parameter.ParameterType.IsArray ? Array.CreateInstance(parameter.ParameterType.GetElementType()!, 0) :
                Activator.CreateInstance(parameter.ParameterType)).ToArray();
            var redactor = Activator.CreateInstance(redactorType, new object[] { Array.Empty<string>() });
            var buildJournal = serviceType.GetMethod("BuildJournal", BindingFlags.Static | BindingFlags.NonPublic)!;
            string Journal(bool excluded) => (string)buildJournal.Invoke(null,
                new[] { constructor.Invoke(Arguments(excluded)), redactor })!;
            Check(Journal(false).Contains(historic, StringComparison.Ordinal), "The support test snapshot must contain real historical journal data.");
            Check(!Journal(true).Contains(historic, StringComparison.Ordinal) && Journal(true).Contains("не включён", StringComparison.Ordinal),
                "An OFF support snapshot must exclude historical lines and explicitly explain the exclusion.");
            File.WriteAllText(preferencePath, "unreadable preference");
            Check(!new LocalPrivacySettings(preferencePath).PersistLogs, "An unreadable saved privacy choice must fail closed for journal writes.");
            var invalidPreferencePath = Path.Combine(root, "invalid-preference-directory");
            Directory.CreateDirectory(invalidPreferencePath);
            Check(!new LocalPrivacySettings(invalidPreferencePath).PersistLogs,
                "An existing invalid or inaccessible preference path is not an absent default: logging must stay OFF.");
        }
        finally
        {
            if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(root)), tempParent, StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(root).StartsWith("zapret-local-privacy-smoke-", StringComparison.Ordinal))
                Directory.Delete(root, recursive: true);
        }
        return checks;
    }

    public sealed class ProbeState
    {
        public string? Secret { get; set; }
        public int Value { get; set; }
    }
}
