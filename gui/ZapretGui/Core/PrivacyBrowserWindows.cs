using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ZapretGui.Core;

/// <summary>
/// Official policy references (checked 2026-10-08):
/// https://raw.githubusercontent.com/chromium/chromium/main/components/policy/resources/templates/policy_definitions/WebRtc/WebRtcIPHandling.yaml
/// https://chromeenterprise.google/policies/atomic-groups/
/// https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/WebRtcLocalhostIpHandling
/// Chrome: WebRtcIPHandling, Windows REG_SZ, >=91, no Windows domain/edition restriction in the policy schema.
/// Edge: WebRtcLocalhostIpHandling, REG_SZ, >=77; Microsoft-account profiles are excluded.
/// Never substitutes Chrome's policy name for Edge's, edits Preferences, or uses browser launch flags.
/// </summary>
public sealed class PrivacyBrowserWindowsBackend : IPrivacyBrowserPolicyBackend
{
    private const string OwnerPath = @"Software\ZapretGUI\Privacy\BrowserPolicyOwnership";
    private readonly object _sync = new();

    public PrivacyBrowserProbe Read(PrivacyBrowserKind browser)
    {
        if (browser == PrivacyBrowserKind.Firefox)
            return new(true, false, false, false, false, null, null,
                "Firefox: встроенное управление WebRTC этим приложением не поддерживается. Настройки браузера не изменяются.");
        if (!OperatingSystem.IsWindows())
            return new(false, false, false, false, false, null, null, "Поддерживается только Windows.");
        try
        {
            var path = PolicyPath(browser);
            using var currentUser = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var localMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var policy = currentUser.OpenSubKey(path, writable: false);
            using var marker = currentUser.OpenSubKey(OwnerPath, writable: false);
            var value = ReadValue(policy, PrivacyBrowserController.PolicyName(browser));
            var tokenValue = ReadValue(marker, browser.ToString());
            var token = tokenValue is { IsString: true } ? tokenValue.Value : tokenValue is null ? null : "invalid-owner-type";
            bool other = HasPolicies(policy, PrivacyBrowserController.PolicyName(browser));
            using var machinePolicy = localMachine.OpenSubKey(path, writable: false);
            bool managed = HasPolicies(machinePolicy, null) || HasCloudEnrollment(currentUser, localMachine, browser);
            if (Environment.Is64BitOperatingSystem)
            {
                using var machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
                using var user32 = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry32);
                using var policy32 = machine32.OpenSubKey(path, writable: false);
                using var userPolicy32 = user32.OpenSubKey(path, writable: false);
                managed |= HasPolicies(policy32, null) || HasCloudEnrollment(user32, machine32, browser);
                other |= HasPolicies(userPolicy32, PrivacyBrowserController.PolicyName(browser));
                // Policies is normally shared between registry views; reject a redirected foreign value if encountered.
                var value32 = ReadValue(userPolicy32, PrivacyBrowserController.PolicyName(browser));
                if (value32 is not null && value32 != value)
                    managed = true;
            }

            var device = DeviceManagement();
            if (!device.Known)
                return new(false, false, false, managed, other, value, token,
                    "Не удалось подтвердить отсутствие доменного, Entra или MDM-управления. Изменения заблокированы.");
            managed |= device.Managed || HasCachedCloudPolicy(browser);
            var version = DetectBrowserVersion(browser);
            bool installed = version is not null;
            bool supported = installed && version!.Major >= (browser == PrivacyBrowserKind.Chrome ? 91 : 77);
            string detail = installed
                ? $"Обнаружен {BrowserName(browser)} {version}; проверены HKCU/HKLM, доменное/Entra/MDM-управление и кэш политик."
                : $"{BrowserName(browser)} не найден в стандартной папке установки; версия и применимость не подтверждены.";
            if (installed && !supported)
                detail += " Версия не поддерживает выбранную политику.";
            if (browser == PrivacyBrowserKind.Edge)
            {
                // Without an in-browser per-profile check, personal Microsoft-account eligibility cannot be proven.
                // Prefer an honest unsupported result to an ignored registry value presented as protection.
                supported = false;
                detail += " Edge: политика не применяется к профилям Microsoft account. Тип профиля не подтверждён; настройка из приложения недоступна.";
            }
            return new(true, installed, supported, managed, other, value, token, detail);
        }
        catch
        {
            return new(false, false, false, false, false, null, null,
                "Не удалось прочитать версию или все источники управления браузером. Изменения заблокированы.");
        }
    }

    public void Write(PrivacyBrowserKind browser, PrivacyBrowserProbe expected,
        PrivacyBrowserRegistryValue? value, string? ownerToken)
    {
        lock (_sync)
        {
            if (browser == PrivacyBrowserKind.Firefox || value is { IsString: false })
                throw new InvalidOperationException("Unsupported browser policy value.");
            var latest = Read(browser);
            if (latest != expected || !latest.ReadSucceeded || latest.ExternallyManaged || latest.HasOtherPolicies)
                throw new InvalidOperationException("Browser configuration changed externally.");
            if (value is not null && (value.Value != PrivacyBrowserController.PolicyValue ||
                !latest.PolicySupported || latest.CurrentValue is not null || latest.OwnerToken is not null ||
                ownerToken is null || !Guid.TryParseExact(ownerToken, "N", out _)))
                throw new InvalidOperationException("Policy write is not an explicit new supported configuration.");
            if (value is null && latest.OwnerToken is null)
                throw new InvalidOperationException("No application ownership to restore.");

            // KTM makes comparison + policy value + separate owner token atomic. A conflicting
            // nontransactional writer aborts the transaction. Never fall back to an unsafe read/set/delete.
            // https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regcreatekeytransactedw
            using var transaction = CreateTransaction(IntPtr.Zero, IntPtr.Zero, 0, 0, 0, 5_000,
                "ZapretGUI explicitly consented browser policy");
            if (transaction.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            using var currentUser = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var marker = OpenTransacted(currentUser, OwnerPath, transaction);
            using var key = OpenTransacted(currentUser, PolicyPath(browser), transaction);
            var name = PrivacyBrowserController.PolicyName(browser);
            if (ReadValue(key, name) != latest.CurrentValue || HasPolicies(key, name) ||
                ReadValue(marker, browser.ToString()) != (latest.OwnerToken is null ? null : new PrivacyBrowserRegistryValue(latest.OwnerToken)))
                throw new InvalidOperationException("Policy or ownership changed before transactional mutation.");
            if (ownerToken is not null)
            {
                // This marker is in our own tree, not an unrecognized fake browser policy.
                marker.SetValue(browser.ToString(), ownerToken, RegistryValueKind.String);
                key.SetValue(name, value!.Value, RegistryValueKind.String);
            }
            else
            {
                // Only this exact value is removed, never a policy key, subtree, or another product's settings.
                key.DeleteValue(name, throwOnMissingValue: false);
                marker.DeleteValue(browser.ToString(), throwOnMissingValue: false);
            }
            // Recheck non-registry management sources immediately before commit too. No transaction
            // can guarantee the absence of a new organization policy or enrollment after this check.
            var device = DeviceManagement();
            if (!device.Known || device.Managed || HasCachedCloudPolicy(browser))
                throw new InvalidOperationException("Device/browser management changed during mutation.");
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var machinePolicy = machine.OpenSubKey(PolicyPath(browser), writable: false);
            if (HasPolicies(machinePolicy, null) || HasCloudEnrollment(currentUser, machine, browser))
                throw new InvalidOperationException("Machine/browser policy changed during mutation.");
            if (Environment.Is64BitOperatingSystem)
            {
                using var machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
                using var user32 = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry32);
                using var machinePolicy32 = machine32.OpenSubKey(PolicyPath(browser), writable: false);
                if (HasPolicies(machinePolicy32, null) || HasCloudEnrollment(user32, machine32, browser))
                    throw new InvalidOperationException("32-bit machine/browser policy changed during mutation.");
            }
            if (!CommitTransaction(transaction)) throw new Win32Exception(Marshal.GetLastWin32Error());
            // Disposing an uncommitted transaction automatically rolls it back, including new keys.
        }
    }

    private static RegistryKey OpenTransacted(RegistryKey root, string path, SafeFileHandle transaction)
    {
        const int keyReadWrite64 = 0x2001F | 0x0100;
        var error = RegCreateKeyTransacted(root.Handle, path, 0, null, 0, keyReadWrite64, IntPtr.Zero,
            out var handle, out _, transaction, IntPtr.Zero);
        if (error != 0)
        {
            handle?.Dispose();
            throw new Win32Exception(error);
        }
        try { return RegistryKey.FromHandle(handle, RegistryView.Registry64); }
        catch { handle.Dispose(); throw; }
    }

    public static string PolicyPath(PrivacyBrowserKind browser) => browser switch
    {
        PrivacyBrowserKind.Chrome => @"Software\Policies\Google\Chrome",
        PrivacyBrowserKind.Edge => @"Software\Policies\Microsoft\Edge",
        _ => throw new ArgumentOutOfRangeException(nameof(browser)),
    };

    private static PrivacyBrowserRegistryValue? ReadValue(RegistryKey? key, string name)
    {
        if (key is null || !key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            return null;
        var kind = key.GetValueKind(name);
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return new(value as string ?? "<non-string>", kind == RegistryValueKind.String && value is string);
    }

    private static bool HasPolicies(RegistryKey? key, string? allowedValue)
    {
        if (key is null) return false;
        if (key.GetValueNames().Any(name => !string.Equals(name, allowedValue, StringComparison.OrdinalIgnoreCase)))
            return true;
        foreach (var child in key.GetSubKeyNames())
        {
            using var subkey = key.OpenSubKey(child, writable: false);
            if (subkey is null || HasPolicies(subkey, null)) return true;
        }
        return false;
    }

    private static bool HasCloudEnrollment(RegistryKey user, RegistryKey machine, PrivacyBrowserKind browser)
    {
        // Machine/user cloud enrollment can outrank a local policy even if the policy root is currently empty.
        var path = browser == PrivacyBrowserKind.Chrome ? @"Software\Google\Chrome\Enrollment" : @"Software\Microsoft\Edge\Enrollment";
        using var userEnrollment = user.OpenSubKey(path, writable: false);
        using var machineEnrollment = machine.OpenSubKey(path, writable: false);
        return HasPolicies(userEnrollment, null) || HasPolicies(machineEnrollment, null);
    }

    private static bool HasCachedCloudPolicy(PrivacyBrowserKind browser)
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            browser == PrivacyBrowserKind.Chrome ? @"Google\Chrome\User Data" : @"Microsoft\Edge\User Data");
        if (!Directory.Exists(data)) return false;
        // Inspect only existence, not profile preferences or private account contents. Any cached cloud policy blocks us.
        foreach (var dir in Directory.EnumerateDirectories(data).Prepend(data))
        {
            var cache = Path.Combine(dir, "Policy");
            if (File.Exists(cache) || (Directory.Exists(cache) && Directory.EnumerateFileSystemEntries(cache).Any()))
                return true;
        }
        return false;
    }

    private static Version? DetectBrowserVersion(PrivacyBrowserKind browser)
    {
        var relative = browser == PrivacyBrowserKind.Chrome ? @"Google\Chrome\Application\chrome.exe" : @"Microsoft\Edge\Application\msedge.exe";
        var versions = new List<Version>();
        foreach (var folder in new[] { Environment.SpecialFolder.LocalApplicationData,
                     Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var baseDir = Environment.GetFolderPath(folder);
            if (string.IsNullOrWhiteSpace(baseDir)) continue;
            var path = Path.Combine(baseDir, relative);
            if (!File.Exists(path)) continue;
            var info = FileVersionInfo.GetVersionInfo(path);
            if (info.ProductName != BrowserName(browser) || info.FileMajorPart < 1)
                return null;
            versions.Add(new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart));
        }
        // If user and system installs disagree, the oldest one is our safe supported-version floor.
        return versions.Count == 0 ? null : versions.Min();
    }

    private static string BrowserName(PrivacyBrowserKind browser) => browser == PrivacyBrowserKind.Chrome ? "Google Chrome" : "Microsoft Edge";

    private static (bool Known, bool Managed) DeviceManagement()
    {
        IntPtr joinName = IntPtr.Zero;
        IntPtr aadInfo = IntPtr.Zero;
        try
        {
            if (NetGetJoinInformation(null, out joinName, out var joinStatus) != 0 || joinStatus == 0)
                return (false, false);
            if (NetGetAadJoinInformation(null, out aadInfo) != 0)
                return (false, false);
            if (IsDeviceRegisteredWithManagement(out var mdm, 0, IntPtr.Zero) != 0)
                return (false, false);
            return (true, joinStatus == 3 || aadInfo != IntPtr.Zero || mdm);
        }
        catch { return (false, false); }
        finally
        {
            if (joinName != IntPtr.Zero) NetApiBufferFree(joinName);
            if (aadInfo != IntPtr.Zero) NetFreeAadJoinInformation(aadInfo);
        }
    }

    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetJoinInformation(string? server, out IntPtr name, out int status);
    [DllImport("netapi32.dll")]
    private static extern int NetApiBufferFree(IntPtr buffer);
    [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int NetGetAadJoinInformation(string? tenant, out IntPtr info);
    [DllImport("netapi32.dll")]
    private static extern void NetFreeAadJoinInformation(IntPtr info);
    [DllImport("mdmregistration.dll", CharSet = CharSet.Unicode)]
    private static extern int IsDeviceRegisteredWithManagement([MarshalAs(UnmanagedType.Bool)] out bool registered, uint length, IntPtr upn);
    [DllImport("ktmw32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateTransaction(IntPtr attributes, IntPtr unitOfWork, uint options,
        uint isolationLevel, uint isolationFlags, uint timeout, string description);
    [DllImport("ktmw32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CommitTransaction(SafeFileHandle transaction);
    [DllImport("advapi32.dll", EntryPoint = "RegCreateKeyTransactedW", CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyTransacted(SafeRegistryHandle root, string subkey, uint reserved,
        string? keyClass, uint options, int access, IntPtr securityAttributes, out SafeRegistryHandle result,
        out uint disposition, SafeFileHandle transaction, IntPtr extendedParameter);
}
