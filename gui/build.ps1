<#
    Сборка ZapretGUI и установка EXE в папку zapret.

    .\build.ps1                 — публикация + копирование в папку zapret по умолчанию
    .\build.ps1 -NoDeploy       — только публикация
    .\build.ps1 -Target "D:\zapret"
#>
[CmdletBinding()]
param(
    [string]$Target,
    [switch]$NoDeploy,
    [string]$Dotnet,
    [switch]$BuildScope
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$proj = Join-Path $root 'ZapretGui\ZapretGui.csproj'
$publish = Join-Path $root 'publish'
if ($BuildScope) {
    & (Join-Path $root '../engine/scope/build.ps1')
}

function Test-DotnetSdk {
    param([string]$Path)
    if ([string]::IsNullOrWhiteSpace($Path) -or -not (Test-Path -LiteralPath $Path)) { return $false }
    try { $sdks = & $Path --list-sdks 2>$null } catch { return $false }
    return [bool](@($sdks) | Where-Object { $_ -match '^\d+\.\d+' })
}

<#
    Установленный в систему dotnet может содержать только рантайм: тогда publish падает
    с «No .NET SDKs were found». Поэтому кандидаты проверяются на реальный SDK,
    включая локальные распаковки SDK рядом с рабочими папками.
#>
function Find-DotnetSdk {
    $candidates = @()
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($null -ne $cmd) { $candidates += $cmd.Source }
    if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT 'dotnet.exe') }

    foreach ($pattern in @(
        (Join-Path $env:USERPROFILE 'Documents\Codex\*\*\work\dotnet-sdk\dotnet.exe'),
        'D:\claude\*\work\dotnet-sdk\dotnet.exe')) {
        $candidates += @(Get-ChildItem -Path $pattern -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -ExpandProperty FullName)
    }

    foreach ($candidate in $candidates) {
        if (Test-DotnetSdk -Path $candidate) { return $candidate }
    }
    return $null
}

if ([string]::IsNullOrWhiteSpace($Dotnet)) {
    $Dotnet = Find-DotnetSdk
    if ($null -eq $Dotnet) {
        throw ".NET 8 SDK не найден: установленный dotnet содержит только рантайм. Установите SDK (https://aka.ms/dotnet/download) или укажите -Dotnet `"путь\к\dotnet.exe`"."
    }
    Write-Host "==> SDK: $Dotnet" -ForegroundColor DarkGray
} elseif (-not (Test-DotnetSdk -Path $Dotnet)) {
    throw "по пути $Dotnet нет .NET SDK (файл отсутствует или это только рантайм)."
}

Write-Host "==> publish" -ForegroundColor Cyan
& $Dotnet publish $proj -c Release -o $publish --nologo
if ($LASTEXITCODE -ne 0) { throw "publish завершился с кодом $LASTEXITCODE" }

$exe = Join-Path $publish 'ZapretGUI.exe'
if (-not (Test-Path $exe)) { throw "EXE не найден: $exe" }
$mb = [math]::Round((Get-Item $exe).Length / 1MB, 1)
Write-Host "==> собрано: $exe ($mb МБ)" -ForegroundColor Green

if ($NoDeploy) { return }

if ([string]::IsNullOrWhiteSpace($Target)) {
    # В составе форка GUI лежит в папке gui, а корень zapret — на уровень выше.
    $candidate = Split-Path -Parent $root
    if (Test-Path -LiteralPath (Join-Path $candidate 'bin\winws.exe')) {
        $Target = $candidate
    } else {
        throw "папка zapret не найдена автоматически. Укажите -Target `"путь\к\zapret`" или используйте -NoDeploy."
    }
}

$Target = [System.IO.Path]::GetFullPath($Target)
if (-not (Test-Path -LiteralPath $Target)) { throw "папка zapret не найдена: $Target" }
if (-not (Test-Path (Join-Path $Target 'bin\winws.exe'))) {
    throw "в $Target нет bin\winws.exe — это не папка zapret"
}

# Права проверяются заранее: иначе ошибка доступа всплывает уже после сборки
# и выглядит как «не удалось скопировать» без объяснения причины.
$probe = Join-Path $Target ('.zapretgui-write-test-' + [Guid]::NewGuid().ToString('N'))
try {
    New-Item -ItemType File -Path $probe -ErrorAction Stop | Out-Null
    Remove-Item $probe -Force -ErrorAction Stop
} catch {
    throw "нет прав на запись в $Target. Закройте Zapret Control Center и запустите PowerShell от имени администратора."
}

# Запущенный экземпляр держит EXE заблокированным
Get-Process -Name 'ZapretGUI' -ErrorAction SilentlyContinue | ForEach-Object {
    Write-Host "==> закрываю запущенный ZapretGUI (PID $($_.Id))" -ForegroundColor Yellow
    try {
        $_.Kill(); $_.WaitForExit(5000)
    } catch {
        throw "не удалось закрыть ZapretGUI (PID $($_.Id)): $($_.Exception.Message). Запустите PowerShell от имени администратора."
    }
}

Copy-Item $exe (Join-Path $Target 'ZapretGUI.exe') -Force
Write-Host "==> установлено: $(Join-Path $Target 'ZapretGUI.exe')" -ForegroundColor Green
