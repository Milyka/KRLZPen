<#
.SYNOPSIS
    Hardened single-file ReadyToRun win-x64 release builder for KRLZ Pen.
.DESCRIPTION
    Publishes a stripped, self-contained single-file KRLZPen.exe into dist/,
    optionally applies Obfuscar symbol hardening (-Obfuscate), packages
    dist\KRLZPen-win-x64.zip, and writes dist\SHA256SUMS.txt.
.EXAMPLE
    .\publish-release.ps1
    .\publish-release.ps1 -Obfuscate
#>
[CmdletBinding()]
param(
    [switch]$Obfuscate,
    [switch]$FrameworkDependent
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$csproj = Join-Path $repoRoot 'KRLZPen.csproj'
$distDir = Join-Path $repoRoot 'dist'
$stageDir = Join-Path $repoRoot 'obj\release-stage'

Write-Host '=== KRLZ Pen Hardened Release Publisher ===' -ForegroundColor Cyan

# Ensure no running instance locks output binaries
Get-Process KRLZPen -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue

if (Test-Path $distDir) { Remove-Item $distDir -Recurse -Force }
if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
New-Item -ItemType Directory -Path $distDir -Force | Out-Null
New-Item -ItemType Directory -Path $stageDir -Force | Out-Null

$selfContained = if ($FrameworkDependent) { 'false' } else { 'true' }

if ($Obfuscate) {
    $obfCmd = Get-Command obfuscar.console -ErrorAction SilentlyContinue
    if (-not $obfCmd) {
        throw "Obfuscar CLI ('obfuscar.console') not found on PATH. Install via: dotnet tool install --global Obfuscar.GlobalTool"
    }

    Write-Host '[1/4] Building Release intermediate for Obfuscar hardening...' -ForegroundColor Yellow
    dotnet build $csproj -c Release -r win-x64 --no-incremental
    if ($LASTEXITCODE -ne 0) { throw "Release build failed with exit code $LASTEXITCODE" }

    $obfIn = Join-Path $repoRoot 'obj\obfuscate-in'
    $obfOut = Join-Path $repoRoot 'obj\obfuscate-out'
    if (Test-Path $obfIn) { Remove-Item $obfIn -Recurse -Force }
    if (Test-Path $obfOut) { Remove-Item $obfOut -Recurse -Force }
    New-Item -ItemType Directory -Path $obfIn -Force | Out-Null
    New-Item -ItemType Directory -Path $obfOut -Force | Out-Null

    $relBin = Join-Path $repoRoot 'bin\Release\net10.0-windows10.0.19041.0\win-x64'
    Copy-Item (Join-Path $relBin '*') $obfIn -Recurse -Force

    Write-Host '[2/4] Running Obfuscar (obfuscar.xml)...' -ForegroundColor Yellow
    Push-Location $repoRoot
    try {
        & obfuscar.console (Join-Path $repoRoot 'obfuscar.xml')
        if ($LASTEXITCODE -ne 0) { throw "Obfuscar failed with exit code $LASTEXITCODE" }
    }
    finally {
        Pop-Location
    }

    Copy-Item (Join-Path $obfOut 'KRLZPen.dll') (Join-Path $relBin 'KRLZPen.dll') -Force
    Remove-Item (Join-Path $obfOut 'Mapping.txt') -Force -ErrorAction SilentlyContinue
}

Write-Host '[3/4] Publishing single-file ReadyToRun win-x64 binary (PDBs stripped)...' -ForegroundColor Yellow
$publishArgs = @(
    'publish', $csproj,
    '-c', 'Release',
    '-r', 'win-x64',
    '--self-contained', $selfContained,
    '-o', $stageDir,
    '-p:PublishSingleFile=true',
    '-p:PublishReadyToRun=true',
    '-p:IncludeNativeLibrariesForSelfExtract=true',
    '-p:EnableCompressionInSingleFile=true',
    '-p:DebugSymbols=false',
    '-p:DebugType=None'
)
& dotnet @publishArgs
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed with exit code $LASTEXITCODE" }

# Strip any leftover symbol or diagnostic files
Get-ChildItem -Path $stageDir -Include '*.pdb', '*.xml', '*.dbg' -Recurse -ErrorAction SilentlyContinue | Remove-Item -Force

$exeStage = Join-Path $stageDir 'KRLZPen.exe'
if (-not (Test-Path $exeStage)) {
    throw "Expected published executable not found at $exeStage"
}

$exeDist = Join-Path $distDir 'KRLZPen.exe'
Copy-Item $exeStage $exeDist -Force

# Assemble clean zip package (exe + LICENSE + README.md)
Write-Host '[4/4] Packaging dist\KRLZPen-win-x64.zip and SHA256SUMS.txt...' -ForegroundColor Yellow
$zipBundleDir = Join-Path $repoRoot 'obj\zip-bundle'
if (Test-Path $zipBundleDir) { Remove-Item $zipBundleDir -Recurse -Force }
New-Item -ItemType Directory -Path $zipBundleDir -Force | Out-Null

Copy-Item $exeDist (Join-Path $zipBundleDir 'KRLZPen.exe') -Force
Copy-Item (Join-Path $repoRoot 'LICENSE') (Join-Path $zipBundleDir 'LICENSE') -Force
Copy-Item (Join-Path $repoRoot 'README.md') (Join-Path $zipBundleDir 'README.md') -Force

$zipDist = Join-Path $distDir 'KRLZPen-win-x64.zip'
Compress-Archive -Path (Join-Path $zipBundleDir '*') -DestinationPath $zipDist -CompressionLevel Optimal -Force

# Compute SHA-256 checksums
$exeHash = (Get-FileHash -Path $exeDist -Algorithm SHA256).Hash.ToLowerInvariant()
$zipHash = (Get-FileHash -Path $zipDist -Algorithm SHA256).Hash.ToLowerInvariant()
$sumsPath = Join-Path $distDir 'SHA256SUMS.txt'
@(
    "$exeHash  KRLZPen.exe"
    "$zipHash  KRLZPen-win-x64.zip"
) | Set-Content -Path $sumsPath -Encoding UTF8

# Cleanup temporary staging directories
Remove-Item $stageDir -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item $zipBundleDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ''
Write-Host 'Release artifacts ready in dist\:' -ForegroundColor Green
Get-ChildItem $distDir | ForEach-Object {
    Write-Host ("  {0,-24} {1,10:N1} KB" -f $_.Name, ($_.Length / 1KB))
}
Write-Host ''
Get-Content $sumsPath | ForEach-Object { Write-Host "  $_" -ForegroundColor DarkGray }
