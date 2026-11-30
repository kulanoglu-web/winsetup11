# Baut FlottPC und – falls Inno Setup installiert ist – das Setup.
# Aufruf:  powershell -ExecutionPolicy Bypass -File .\build.ps1

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Write-Host '==> Veröffentliche FlottPC (self-contained, eine EXE) …' -ForegroundColor Cyan
Remove-Item -Recurse -Force .\publish -ErrorAction SilentlyContinue
dotnet publish .\src\FlottPC.App\FlottPC.App.csproj `
    -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true `
    -o .\publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish fehlgeschlagen' }

$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1

if ($iscc) {
    Write-Host '==> Baue Setup …' -ForegroundColor Cyan
    & $iscc .\installer\FlottPC.iss
    if ($LASTEXITCODE -ne 0) { throw 'Inno Setup fehlgeschlagen' }
    Write-Host "Fertig: $(Resolve-Path .\dist)" -ForegroundColor Green
} else {
    Write-Warning 'Inno Setup 6 nicht gefunden – nur .\publish\FlottPC.exe erstellt.'
    Write-Warning 'Installieren: winget install JRSoftware.InnoSetup'
}
