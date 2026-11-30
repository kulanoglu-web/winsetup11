# Baut FlottPC und das Setup. Visual Studio wird NICHT benötigt.
# Fehlt das .NET 8 SDK oder Inno Setup, wird es per winget nachinstalliert.
# Aufruf: Doppelklick auf bauen.cmd  (oder: powershell -ExecutionPolicy Bypass -File .\build.ps1)

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$isCi = [bool]$env:CI

function Find-Dotnet {
    foreach ($candidate in @((Get-Command dotnet -ErrorAction SilentlyContinue).Source, "$env:ProgramFiles\dotnet\dotnet.exe")) {
        if ($candidate -and (Test-Path $candidate)) {
            $sdks = & $candidate --list-sdks 2>$null
            if ($sdks -match '^8\.') { return $candidate }
        }
    }
    return $null
}

function Find-Iscc {
    @(
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
        "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
}

function Install-WithWinget([string]$id, [string]$name) {
    if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
        throw "$name fehlt und winget ist nicht verfügbar. Bitte $name manuell installieren."
    }
    Write-Host "==> Installiere $name (einmalig) …" -ForegroundColor Cyan
    winget install -e --id $id --accept-source-agreements --accept-package-agreements
}

# 1) .NET 8 SDK
$dotnet = Find-Dotnet
if (-not $dotnet -and -not $isCi) {
    Install-WithWinget 'Microsoft.DotNet.SDK.8' '.NET 8 SDK'
    $dotnet = Find-Dotnet
}
if (-not $dotnet) { throw '.NET 8 SDK nicht gefunden.' }

# 2) Inno Setup (optional – ohne gibt es nur die EXE)
$iscc = Find-Iscc
if (-not $iscc -and -not $isCi) {
    try { Install-WithWinget 'JRSoftware.InnoSetup' 'Inno Setup 6'; $iscc = Find-Iscc }
    catch { Write-Warning $_ }
}

# 3) App veröffentlichen
Write-Host '==> Baue FlottPC (eine EXE, ohne .NET-Installation lauffähig) …' -ForegroundColor Cyan
Remove-Item -Recurse -Force .\publish, .\dist -ErrorAction SilentlyContinue
& $dotnet publish .\src\FlottPC.App\FlottPC.App.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o .\publish
if ($LASTEXITCODE -ne 0) { throw 'Bauen fehlgeschlagen – siehe Meldungen oben.' }

# 4) Setup bauen
if ($iscc) {
    Write-Host '==> Baue Setup …' -ForegroundColor Cyan
    & $iscc .\installer\FlottPC.iss
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup fehlgeschlagen' }
    Write-Host ''
    Write-Host "FERTIG: $(Resolve-Path .\dist)" -ForegroundColor Green
    if (-not $isCi) { Start-Process explorer.exe (Resolve-Path .\dist) }
} else {
    Write-Host ''
    Write-Host "FERTIG (ohne Setup): $(Resolve-Path .\publish\FlottPC.exe)" -ForegroundColor Green
    if (-not $isCi) { Start-Process explorer.exe (Resolve-Path .\publish) }
}
