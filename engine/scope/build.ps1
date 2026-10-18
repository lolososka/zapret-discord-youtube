param([string]$OutputPath = (Join-Path $PSScriptRoot '../../bin/zapret-scope.exe'))
$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$vendor = Join-Path $repoRoot 'gui/work/scope-vendor'
New-Item -ItemType Directory -Path $vendor -Force | Out-Null
$header = Join-Path $vendor 'windivert.h'
if (-not (Test-Path -LiteralPath $header)) {
    Invoke-WebRequest -Uri 'https://raw.githubusercontent.com/basil00/WinDivert/v2.2.2/include/windivert.h' -OutFile $header
}
if ((Get-FileHash -LiteralPath $header -Algorithm SHA256).Hash -ne '5017A1768C1592FD664C0C2D3D2D30F81FAD4AB98D322B1914C6F0A33FCACDF9') { throw 'WinDivert header integrity verification failed.' }
& clang -O2 -Wall -Wextra -Werror -municode -I $vendor (Join-Path $PSScriptRoot 'scope.c') -o $OutputPath -lws2_32 -liphlpapi
if ($LASTEXITCODE -ne 0) { throw 'Native scope build failed.' }
