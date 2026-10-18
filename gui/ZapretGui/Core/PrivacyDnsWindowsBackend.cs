using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace ZapretGui.Core;

/// <summary>
/// Narrow supported Windows 11 DnsClient APIs. Data arrives as JSON, never as executable text.
/// netsh is used only for family-specific DNS assignment, to avoid the cross-family reset behavior
/// of Set-DnsClientServerAddress -ResetServerAddresses. No startup, service or firewall changes.
/// </summary>
public sealed class PrivacyDnsWindowsBackend : IPrivacyDnsBackend
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public async Task<PrivacyDnsInspection> InspectAsync(CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return new PrivacyDnsInspection();
        var output = await RunAsync("Inspect", null, ct).ConfigureAwait(false);
        var result = JsonSerializer.Deserialize<PrivacyDnsInspection>(output, JsonOptions) ??
            throw new InvalidOperationException("Отсутствует ответ Windows DNS-client.");
        if (result.Adapters.Length > 256 || result.DohSettings.Length > 16 || result.Conflicts.Length > 32)
            throw new InvalidOperationException("Недостоверный ответ Windows DNS-client.");
        return result;
    }

    public Task<bool> ProbeProviderAsync(PrivacyDnsProviderSettings provider, CancellationToken ct) =>
        PrivacyDnsProbe.ProbeAsync(provider, ct);

    public async Task WriteDohAsync(string adapterId, PrivacyDnsDohSetting? expected, PrivacyDnsDohSetting? desired, CancellationToken ct)
    {
        if (!Guid.TryParse(adapterId, out _) || expected is null && desired is null) throw new ArgumentException("Не задан адаптер/сервер DNS.");
        await RunAsync("Doh", new { AdapterId = adapterId, Expected = expected, Desired = desired }, ct).ConfigureAwait(false);
    }

    public async Task WriteFamilyAsync(string adapterId, PrivacyDnsFamilyState expected,
        PrivacyDnsFamilyState desired, CancellationToken ct)
    {
        if (!Guid.TryParse(adapterId, out _) || expected.IPv6 != desired.IPv6)
            throw new ArgumentException("Некорректный адаптер/семейство DNS.");
        await RunAsync("Family", new { AdapterId = adapterId, Expected = expected, Desired = desired }, ct).ConfigureAwait(false);
    }

    private static async Task<string> RunAsync(string operation, object? request, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // Base64 JSON is data consumed by a fixed script; no adapter alias, URL or saved address
        // can become a PowerShell token, executable path or command line fragment.
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { Operation = operation, Request = request })));
        string script = "$inputData = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + payload + "')) | ConvertFrom-Json\n" + Script;
        // Windows limits an entire process command line to 32,767 characters. Compress the
        // fixed script+base64 data in memory; no temporary executable/script file is created.
        using var compressedBuffer = new MemoryStream();
        using (var gzip = new GZipStream(compressedBuffer, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(script));
        string compressed = Convert.ToBase64String(compressedBuffer.ToArray());
        string bootstrap = "$gz=[IO.Compression.GZipStream]::new([IO.MemoryStream]::new([Convert]::FromBase64String('" + compressed +
            "')),[IO.Compression.CompressionMode]::Decompress);$rd=[IO.StreamReader]::new($gz,[Text.Encoding]::UTF8);" +
            "try { & ([ScriptBlock]::Create($rd.ReadToEnd())) } finally { $rd.Dispose();$gz.Dispose() }";
        string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(bootstrap));
        if (encoded.Length > 30_000) throw new InvalidOperationException("Операция DNS превышает безопасный размер.");
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe"),
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand", encoded })
            psi.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = psi };
        var output = new StringBuilder();
        bool excessiveOutput = false;
        object outputLock = new();
        var outDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var errDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) { outDone.TrySetResult(); return; }
            lock (outputLock)
            {
                if (output.Length + e.Data.Length > 262_144) excessiveOutput = true;
                else output.AppendLine(e.Data);
            }
        };
        // Do not surface raw PowerShell/registry output (network names and addresses) in logs/UI.
        process.ErrorDataReceived += (_, e) => { if (e.Data is null) errDone.TrySetResult(); };
        ct.ThrowIfCancellationRequested();
        if (!process.Start()) throw new InvalidOperationException("Windows DNS-client не запущен.");
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            await Task.WhenAny(Task.WhenAll(outDone.Task, errDone.Task), Task.Delay(1500, CancellationToken.None)).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already exited */ }
            if (ct.IsCancellationRequested) throw;
            throw new TimeoutException("Windows DNS-client не ответил вовремя.");
        }
        if (process.ExitCode != 0 || excessiveOutput)
            throw new InvalidOperationException("Windows отклонил операцию DNS или состояние изменилось вне приложения.");
        lock (outputLock) return output.ToString().Trim();
    }

    // Consulted official API documentation:
    // https://learn.microsoft.com/powershell/module/dnsclient/set-dnsclientdohserveraddress
    // https://learn.microsoft.com/windows-server/administration/windows-commands/netsh-interface
    private const string Script = """
        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        $providerAddresses = @('1.1.1.1','1.0.0.1','2606:4700:4700::1111','2606:4700:4700::1001','9.9.9.9','149.112.112.112','2620:fe::fe','2620:fe::9')

        function Get-CanonicalServers($values) {
            $result = @()
            foreach ($address in @($values)) {
                if ([string]::IsNullOrWhiteSpace([string]$address)) { continue }
                $result += ([Net.IPAddress]::Parse([string]$address)).ToString()
            }
            return $result
        }
        function Test-Servers($first, $second) {
            $left = @(Get-CanonicalServers $first)
            $right = @(Get-CanonicalServers $second)
            if ($left.Count -ne $right.Count) { return $false }
            for ($i = 0; $i -lt $left.Count; $i++) { if ($left[$i] -cne $right[$i]) { return $false } }
            return $true
        }
        function Get-Family($adapter, [bool]$ipv6, $bindings) {
            $component = 'ms_tcpip'
            $service = 'Tcpip'
            $family = 'IPv4'
            if ($ipv6) { $component = 'ms_tcpip6'; $service = 'Tcpip6'; $family = 'IPv6' }
            $binding = @($bindings | Where-Object { $_.Name -eq $adapter.Name -and $_.ComponentID -eq $component })
            # Unbound/down hidden adapters are ordinary on Windows. Preserve them as unknown/
            # disabled rather than failing the whole inventory; an active such adapter still
            # blocks the engine's single-physical-adapter safety check.
            if ($binding.Count -ne 1) {
                return @{ IPv6 = $ipv6; Enabled = $false; SourceKnown = $false; Automatic = $true;
                    StaticServers = @(); EffectiveServers = @(); ProfileConflict = $false }
            }
            $enabled = [bool]$binding[0].Enabled
            $guid = ([guid]$adapter.InterfaceGuid).ToString('B')
            $path = 'HKLM:\SYSTEM\CurrentControlSet\Services\' + $service + '\Parameters\Interfaces\' + $guid
            $known = $false
            $static = @()
            $profile = $false
            $override = $false
            # Windows Settings stores per-interface DoH overrides under Dnscache, not
            # just the protocol's TCP/IP key. Either GUID spelling is treated as foreign.
            $dohRoot = 'HKLM:\SYSTEM\CurrentControlSet\Services\Dnscache\InterfaceSpecificParameters\'
            foreach ($guidName in @($guid, ([guid]$adapter.InterfaceGuid).ToString('D'))) {
                if (Test-Path -LiteralPath ($dohRoot + $guidName + '\DohInterfaceSettings')) { $override = $true }
                if (Test-Path -LiteralPath ($dohRoot + $guidName)) {
                    $interfaceKey = Get-Item -LiteralPath ($dohRoot + $guidName)
                    if (@($interfaceKey.GetValueNames() | Where-Object { $_ -match 'Doh|Dot|Ddr' }).Count -gt 0) { $override = $true }
                }
            }
            if (Test-Path -LiteralPath $path) {
                $key = Get-Item -LiteralPath $path
                $raw = $key.GetValue('NameServer', $null)
                if ($null -eq $raw -or $raw -is [string] -or $raw -is [string[]]) {
                    $known = $true
                    $static = @(Get-CanonicalServers @(([string]::Join(' ', @($raw))) -split '[,;\s]+'))
                }
                $profile = -not [string]::IsNullOrWhiteSpace([string]$key.GetValue('ProfileNameServer', ''))
                if (Test-Path -LiteralPath ($path + '\DohInterfaceSettings')) { $override = $true }
            } elseif (-not $enabled) { $known = $true }
            $effective = @()
            if ($enabled) {
                $dns = @(Get-DnsClientServerAddress -InterfaceIndex $adapter.InterfaceIndex -AddressFamily $family)
                if ($dns.Count -ne 1) { $known = $false }
                else { $effective = @(Get-CanonicalServers @($dns[0].ServerAddresses)) }
            }
            return @{ IPv6 = $ipv6; Enabled = $enabled; SourceKnown = $known; Automatic = ($static.Count -eq 0);
                StaticServers = @($static); EffectiveServers = @($effective); ProfileConflict = ($profile -or $override) }
        }
        function Get-Doh($address, $entries = $null) {
            $ip = ([Net.IPAddress]::Parse([string]$address)).ToString()
            $all = @($entries)
            if ($null -eq $entries) { $all = @(Get-DnsClientDohServerAddress) }
            $found = @($all | Where-Object { ([Net.IPAddress]::Parse([string]$_.ServerAddress)).ToString() -eq $ip })
            if ($found.Count -gt 1) { throw 'DoH state is ambiguous' }
            if ($found.Count -eq 0) { return $null }
            return @{ ServerAddress = $ip; Template = [string]$found[0].DohTemplate;
                AutoUpgrade = [bool]$found[0].AutoUpgrade; AllowFallbackToUdp = [bool]$found[0].AllowFallbackToUdp }
        }
        function Test-Doh($first, $second) {
            if ($null -eq $first -or $null -eq $second) { return ($null -eq $first -and $null -eq $second) }
            return (Test-Servers @($first.ServerAddress) @($second.ServerAddress)) -and
                $first.Template -ceq $second.Template -and [bool]$first.AutoUpgrade -eq [bool]$second.AutoUpgrade -and
                [bool]$first.AllowFallbackToUdp -eq [bool]$second.AllowFallbackToUdp
        }
        function Test-Family($first, $second) {
            return [bool]$first.SourceKnown -and [bool]$second.SourceKnown -and
                [bool]$first.IPv6 -eq [bool]$second.IPv6 -and [bool]$first.Enabled -eq [bool]$second.Enabled -and
                [bool]$first.Automatic -eq [bool]$second.Automatic -and (Test-Servers $first.StaticServers $second.StaticServers)
        }
        function Get-State {
            $os = Get-CimInstance -ClassName Win32_OperatingSystem
            $supported = [int]$os.BuildNumber -ge 22000 -and [int]$os.ProductType -eq 1
            foreach ($name in @('Get-DnsClientDohServerAddress','Add-DnsClientDohServerAddress','Set-DnsClientDohServerAddress','Remove-DnsClientDohServerAddress')) {
                if (-not (Get-Command -Name $name -ErrorAction SilentlyContinue)) { $supported = $false }
            }
            $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
            $admin = ([Security.Principal.WindowsPrincipal]::new($identity)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
            if (-not $supported) { return @{ Supported = $false; Administrator = $admin; ManagedNetwork = $false; Conflicts = @(); Adapters = @(); DohSettings = @() } }
            $managed = [bool](Get-CimInstance -ClassName Win32_ComputerSystem).PartOfDomain
            if (@(Get-DnsClientNrptPolicy -Effective).Count -gt 0) { $managed = $true }
            $conflicts = @()
            if (Test-Path -LiteralPath 'HKLM:\SOFTWARE\Policies\Microsoft\Windows NT\DNSClient') { $conflicts += 'DNSClient policy exists' }
            # Explicit global encryption/DDR overrides can disable DoH regardless of per-server
            # flags. Their evolving numeric schema is deliberately not guessed or rewritten.
            $globalDnsPath = 'HKLM:\SYSTEM\CurrentControlSet\Services\Dnscache\Parameters'
            if (Test-Path -LiteralPath $globalDnsPath) {
                $globalDnsKey = Get-Item -LiteralPath $globalDnsPath
                if (@($globalDnsKey.GetValueNames() | Where-Object { $_ -match 'Doh|Dot|Ddr' }).Count -gt 0) {
                    $conflicts += 'Explicit global encryption/DDR configuration exists'
                }
            }
            $profiles = @(Get-NetConnectionProfile -ErrorAction SilentlyContinue)
            if (@($profiles | Where-Object { $_.NetworkCategory -eq 'DomainAuthenticated' }).Count -gt 0) { $managed = $true }
            $bindings = @(Get-NetAdapterBinding -Name '*' -IncludeHidden -AllBindings)
            $adapters = @()
            foreach ($adapter in @(Get-NetAdapter -IncludeHidden)) {
                # Loopback is not an external network path; all other Up virtual/tunnel adapters block application.
                if ([int]$adapter.InterfaceType -eq 24) { continue }
                $v4 = Get-Family $adapter $false $bindings
                $v6 = Get-Family $adapter $true $bindings
                $client = @(Get-DnsClient -InterfaceIndex $adapter.InterfaceIndex)
                $suffix = @($client | Where-Object { -not [string]::IsNullOrWhiteSpace([string]$_.ConnectionSpecificSuffix) }).Count -gt 0
                $physical = [bool]$adapter.HardwareInterface -and [int]$adapter.InterfaceType -in @(6,71) -and
                    [string]$adapter.InterfaceDescription -notmatch 'Bluetooth|VPN|Virtual|TAP|TUN'
                $adapters += @{ Id = ([guid]$adapter.InterfaceGuid).ToString('D'); Name = [string]$adapter.Name;
                    InterfaceIndex = [int]$adapter.InterfaceIndex; Active = ([string]$adapter.Status -eq 'Up'); Physical = $physical;
                    ConflictingConfiguration = ($suffix -or $v4.ProfileConflict -or $v6.ProfileConflict); IPv4 = $v4; IPv6 = $v6 }
            }
            $doh = @()
            $knownDoh = @(Get-DnsClientDohServerAddress)
            foreach ($address in $providerAddresses) { $entry = Get-Doh $address $knownDoh; if ($null -ne $entry) { $doh += $entry } }
            return @{ Supported = $supported; Administrator = $admin; ManagedNetwork = $managed;
                Conflicts = @($conflicts); Adapters = @($adapters); DohSettings = @($doh) }
        }
        function Invoke-Netsh($arguments) {
            & ($env:SystemRoot + '\System32\netsh.exe') @arguments | Out-Null
            if ($LASTEXITCODE -ne 0) { throw 'Windows rejected family DNS assignment' }
        }

        try {
            switch ([string]$inputData.Operation) {
                'Inspect' { Get-State | ConvertTo-Json -Depth 12 -Compress }
                'Doh' {
                    $request = $inputData.Request
                    $address = $request.Desired.ServerAddress
                    if ($null -eq $request.Desired) { $address = $request.Expected.ServerAddress }
                    $address = ([Net.IPAddress]::Parse([string]$address)).ToString()
                    if ($address -notin $providerAddresses) { throw 'Unknown built-in server' }
                    $actual = Get-Doh $address
                    if (-not (Test-Doh $actual $request.Expected)) { throw 'DoH ownership check failed' }
                    if (-not (Test-Doh $actual $request.Desired)) {
                        # Global resolver definitions are not adapter-local. Do not change an entry
                        # used by any foreign adapter, even if it is currently disconnected.
                        $state = Get-State
                        $id = [guid]$request.AdapterId
                        foreach ($adapter in @($state.Adapters)) {
                            if ([guid]$adapter.Id -eq $id) { continue }
                            foreach ($familyState in @($adapter.IPv4, $adapter.IPv6)) {
                                foreach ($used in @($familyState.StaticServers) + @($familyState.EffectiveServers)) {
                                    if (([Net.IPAddress]::Parse([string]$used)).ToString() -eq $address) { throw 'Resolver definition is shared by another adapter' }
                                }
                            }
                        }
                        if (-not (Test-Doh (Get-Doh $address) $request.Expected)) { throw 'DoH state changed during safety check' }
                    }
                    if ($null -eq $request.Desired) {
                        Remove-DnsClientDohServerAddress -ServerAddress $address -Confirm:$false | Out-Null
                    } else {
                        if ([string]$request.Desired.Template -cnotin @('https://cloudflare-dns.com/dns-query','https://dns.quad9.net/dns-query')) { throw 'Unknown built-in template' }
                        if ($null -eq $actual) {
                            Add-DnsClientDohServerAddress -ServerAddress $address -DohTemplate ([string]$request.Desired.Template) -AutoUpgrade ([bool]$request.Desired.AutoUpgrade) -AllowFallbackToUdp ([bool]$request.Desired.AllowFallbackToUdp) | Out-Null
                        } else {
                            Set-DnsClientDohServerAddress -ServerAddress $address -DohTemplate ([string]$request.Desired.Template) -AutoUpgrade ([bool]$request.Desired.AutoUpgrade) -AllowFallbackToUdp ([bool]$request.Desired.AllowFallbackToUdp) | Out-Null
                        }
                    }
                    if (-not (Test-Doh (Get-Doh $address) $request.Desired)) { throw 'DoH postcondition failed' }
                    '{"Success":true}'
                }
                'Family' {
                    $request = $inputData.Request
                    $id = [guid]$request.AdapterId
                    $matches = @(Get-NetAdapter -IncludeHidden | Where-Object { [guid]$_.InterfaceGuid -eq $id })
                    if ($matches.Count -ne 1) { throw 'Adapter unavailable' }
                    $adapter = $matches[0]
                    $ipv6 = [bool]$request.Desired.IPv6
                    if ($ipv6 -ne [bool]$request.Expected.IPv6) { throw 'Family mismatch' }
                    $bindings = @(Get-NetAdapterBinding -Name '*' -IncludeHidden -AllBindings)
                    $actual = Get-Family $adapter $ipv6 $bindings
                    if (-not (Test-Family $actual $request.Expected)) { throw 'Adapter ownership check failed' }
                    # netsh exposes a registration option alongside DNS assignment. Supply the
                    # current mode explicitly rather than relying on a default which could change
                    # unrelated dynamic-registration preferences.
                    $clients = @(Get-DnsClient -InterfaceIndex $adapter.InterfaceIndex)
                    if ($clients.Count -ne 1) { throw 'DNS registration state is ambiguous' }
                    $client = $clients[0]
                    $propertyNames = @($client.PSObject.Properties.Name)
                    if ('RegisterThisConnectionsAddress' -notin $propertyNames -or 'UseSuffixWhenRegistering' -notin $propertyNames) { throw 'DNS registration state is unavailable' }
                    $registerAddress = [bool]$client.RegisterThisConnectionsAddress
                    $registerSuffix = [bool]$client.UseSuffixWhenRegistering
                    if (-not $registerAddress -and $registerSuffix) { throw 'DNS registration flags cannot be preserved by netsh' }
                    $register = 'register=none'
                    if ($registerAddress) {
                        $register = 'register=primary'
                        if ($registerSuffix) { $register = 'register=both' }
                    }
                    $family = 'ipv4'
                    $addressFamily = [Net.Sockets.AddressFamily]::InterNetwork
                    if ($ipv6) { $family = 'ipv6'; $addressFamily = [Net.Sockets.AddressFamily]::InterNetworkV6 }
                    $name = 'name=' + [int]$adapter.InterfaceIndex
                    $servers = @(Get-CanonicalServers $request.Desired.StaticServers)
                    if ($servers.Count -gt 8) { throw 'Too many saved DNS servers' }
                    foreach ($server in $servers) {
                        if ([Net.IPAddress]::Parse($server).AddressFamily -ne $addressFamily) { throw 'Address family mismatch' }
                    }
                    if ([bool]$request.Desired.Automatic) {
                        if ($servers.Count -ne 0) { throw 'Invalid automatic assignment' }
                        Invoke-Netsh -arguments @('interface',$family,'set','dnsservers',$name,'source=dhcp',$register)
                    } else {
                        if ($servers.Count -eq 0) { throw 'Empty static assignment is not supported' }
                        Invoke-Netsh -arguments @('interface',$family,'set','dnsservers',$name,'source=static',('address=' + $servers[0]),$register,'validate=no')
                        for ($i = 1; $i -lt $servers.Count; $i++) {
                            Invoke-Netsh -arguments @('interface',$family,'add','dnsservers',$name,('address=' + $servers[$i]),('index=' + ($i + 1)),'validate=no')
                        }
                    }
                    $after = Get-Family $adapter $ipv6 $bindings
                    if (-not (Test-Family $after $request.Desired)) { throw 'Adapter postcondition failed' }
                    '{"Success":true}'
                }
                default { throw 'Unknown DNS operation' }
            }
        } catch {
            # A bounded generic error only; do not emit network configuration or exception contents.
            [Console]::Error.WriteLine('Windows DNS operation failed or external configuration changed.')
            exit 1
        }
        """;
}
