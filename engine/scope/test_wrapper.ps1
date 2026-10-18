# Run elevated. Tests only a newly allocated loopback UDP port; never stops an
# existing GUI, service, engine or shared WinDivert driver.
param([Parameter(Mandatory)][string]$ReportPath)
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$testRoot = Join-Path $repoRoot ('gui/work/scope-wrapper-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
foreach ($file in @('zapret-scope.exe','winws.exe','WinDivert.dll','WinDivert64.sys','cygwin1.dll')) {
    Copy-Item -LiteralPath (Join-Path $repoRoot ('bin/' + $file)) -Destination $testRoot
}
$rulesPath = Join-Path $testRoot 'rules.txt'
[IO.File]::WriteAllText($rulesPath, [Diagnostics.Process]::GetCurrentProcess().MainModule.FileName + "`n", [Text.UTF8Encoding]::new($false))
$server = [Net.Sockets.UdpClient]::new([Net.IPEndPoint]::new([Net.IPAddress]::Loopback,0))
$server.Client.ReceiveTimeout = 4000
$port = $server.Client.LocalEndPoint.Port
$process = $null
$childPid = 0
$outPath = Join-Path $testRoot 'stdout.txt'
$errorPath = Join-Path $testRoot 'stderr.txt'
$report = [ordered]@{ ready=$false; echo=$false; ownedChildStopped=$false; loopbackPort=$port; error=''; evidenceDirectory=$testRoot }
try {
    $nativeArguments = '--rules "' + $rulesPath + '" -- "--wf-raw=outbound and loopback and ip and ip.DstAddr == 127.0.0.1 and udp and udp.DstPort == ' + $port + '" --filter-udp=' + $port
    $process = Start-Process -FilePath (Join-Path $testRoot 'zapret-scope.exe') -ArgumentList $nativeArguments -WorkingDirectory (Join-Path $testRoot '.') -RedirectStandardOutput $outPath -RedirectStandardError $errorPath -PassThru -WindowStyle Hidden
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        Start-Sleep -Milliseconds 100
        $output = Get-Content -LiteralPath $outPath -Raw -ErrorAction SilentlyContinue
        $process.Refresh()
        if ($process.HasExited) { throw ('Native wrapper exited: ' + (Get-Content -LiteralPath $errorPath -Raw)) }
    } until (($output -match '(?m)^scope: ready\r?$') -or [DateTime]::UtcNow -gt $deadline)
    if ($output -notmatch '(?m)^scope: ready\r?$') { throw 'Native engine readiness was not confirmed.' }
    $report.ready=$true
    if ($output -notmatch 'child PID (\d+)') { throw 'The owned engine identity was not reported.' }
    $childPid=[int]$Matches[1]
    $childIdentity = Get-CimInstance Win32_Process -Filter ('ProcessId=' + $childPid)
    if ($childIdentity.ParentProcessId -ne $process.Id -or $childIdentity.ExecutablePath -ne (Join-Path $testRoot 'winws.exe')) { throw 'Unexpected child identity.' }
    $client = [Net.Sockets.UdpClient]::new()
    try {
        $payload=[Text.Encoding]::UTF8.GetBytes('scope-loopback')
        [void]$client.Send($payload,$payload.Length,[Net.IPEndPoint]::new([Net.IPAddress]::Loopback,$port))
        $sender=[Net.IPEndPoint]::new([Net.IPAddress]::Any,0)
        $received=$server.Receive([ref]$sender)
        $report.echo=([Text.Encoding]::UTF8.GetString($received) -eq 'scope-loopback')
        if (-not $report.echo) { throw 'The unchanged loopback packet did not arrive.' }
    } finally { $client.Dispose() }
    # Kill only this test parent (not tree): kill-on-close Job must stop its child.
    $process.Kill()
    [void]$process.WaitForExit(5000)
    $deadline=[DateTime]::UtcNow.AddSeconds(5)
    do { Start-Sleep -Milliseconds 100; $survivor=Get-Process -Id $childPid -ErrorAction SilentlyContinue } until (-not $survivor -or [DateTime]::UtcNow -gt $deadline)
    $report.ownedChildStopped=(-not $survivor)
    if ($survivor) { throw 'The owned engine survived parent termination.' }
} catch { $report.error=$_.Exception.Message }
finally {
    if ($process) { try { if (-not $process.HasExited) { $process.Kill();[void]$process.WaitForExit(5000) } } catch { }; $process.Dispose() }
    $server.Dispose()
    [IO.File]::WriteAllText($ReportPath,($report | ConvertTo-Json),[Text.UTF8Encoding]::new($false))
}
if ($report.error -or -not $report.ready -or -not $report.echo -or -not $report.ownedChildStopped) { exit 1 }
