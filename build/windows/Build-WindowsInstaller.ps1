<#
.SYNOPSIS
  Builds the TindahanMate POS Windows installer: self-contained unpackaged publish + Inno Setup 6.

.DESCRIPTION
  1. dotnet publish the MAUI app for win-x64 (Release, self-contained .NET + Windows App SDK, unpackaged).
  2. Compile build/windows/TindahanMatePOS.iss with ISCC.exe.
  Output: artifacts/windows/TindahanMatePOS-Setup-<version>-win-x64.exe

  No certificate or password is needed or stored. The installer is unsigned for now, so Windows SmartScreen
  shows "Windows protected your PC" on first run: click "More info" -> "Run anyway".
  See docs/DEVELOPMENT.md §6b.

.PARAMETER Beta
  Builds the Beta app instead (docs/BETA.md): TindahanMateBeta-Setup-<version>-win-x64.exe, installed next to the live app.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\windows\Build-WindowsInstaller.ps1
#>
[CmdletBinding()]
param(
    [string] $Configuration = 'Release',
    [string] $IsccPath,
    [switch] $Beta
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot   = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$appProject = Join-Path $repoRoot 'src\Clients\UniversalPOS.App\UniversalPOS.App.csproj'
$issFile    = Join-Path $PSScriptRoot 'TindahanMatePOS.iss'
$publishDir = Join-Path $repoRoot $(if ($Beta) { 'artifacts\beta\windows' } else { 'artifacts\windows\publish' })
$product    = if ($Beta) { 'TindahanMate Beta' } else { 'TindahanMate POS' }
$filePrefix = if ($Beta) { 'TindahanMateBeta' } else { 'TindahanMatePOS' }
$exeName    = if ($Beta) { 'UniversalPOS.App.Beta.exe' } else { 'UniversalPOS.App.exe' }
$outputDir  = Join-Path $repoRoot 'artifacts\windows'
$tfm        = 'net10.0-windows10.0.19041.0'

# Version comes from the csproj (ApplicationDisplayVersion), the same number the Android build uses.
[xml] $csproj = Get-Content $appProject
$versionNode = $csproj.SelectSingleNode('//ApplicationDisplayVersion')
if (-not $versionNode) { throw "ApplicationDisplayVersion not found in $appProject" }
$version = $versionNode.InnerText.Trim()
Write-Host "$product $version ($Configuration)" -ForegroundColor Cyan

# Find ISCC.exe (Inno Setup 6): parameter, PATH, machine install, per-user (winget) install.
if (-not $IsccPath) {
    $candidates = @(
        (Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe'),
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe')
    ) | Where-Object { $_ -and (Test-Path $_) }
    $IsccPath = $candidates | Select-Object -First 1
}
if (-not $IsccPath) {
    throw "Inno Setup 6 not found. Install it with:  winget install --id JRSoftware.InnoSetup -e   (then open a new PowerShell)"
}

# 1. Publish. Clean the folder first so no file from an older build ends up in the installer.
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
$edition = @(if ($Beta) { '-p:Beta=true' })
& dotnet publish $appProject @edition `
    -f $tfm `
    -c $Configuration `
    -p:RuntimeIdentifierOverride=win-x64 `
    -p:SelfContained=true `
    -p:WindowsPackageType=None `
    -p:WindowsAppSDKSelfContained=true `
    -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }

$exe = Join-Path $publishDir $exeName
if (-not (Test-Path $exe)) { throw "Publish output has no ${exeName}: $publishDir" }

# 2. Installer.
$issEdition = @(if ($Beta) { '/DBeta' })
& $IsccPath @issEdition "/DAppVersion=$version" "/DSourceDir=$publishDir" "/DOutputDir=$outputDir" $issFile
if ($LASTEXITCODE -ne 0) { throw "ISCC failed ($LASTEXITCODE)" }

$setup = Join-Path $outputDir "$filePrefix-Setup-$version-win-x64.exe"
$hash  = (Get-FileHash $setup -Algorithm SHA256).Hash
Write-Host ""
Write-Host "Installer: $setup" -ForegroundColor Green
Write-Host "SHA-256:   $hash"
