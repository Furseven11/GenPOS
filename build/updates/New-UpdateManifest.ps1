<#
.SYNOPSIS
  Prepares an update release: copies the built APK and/or Windows setup into artifacts\updates and writes manifest.json.

.DESCRIPTION
  Run after Build-AndroidApk.ps1 and/or Build-WindowsInstaller.ps1. Then upload EVERYTHING in artifacts\updates to the
  "updates" folder of pos.fourseventechnology.com (Hostinger File Manager or FileZilla). See docs/DEVELOPMENT.md §6c.

  - The version comes from the app's csproj (ApplicationDisplayVersion), the same as the build scripts.
  - A platform you did not build this time keeps its current entry: the script reads the live manifest.json first.
  - Each entry has the file's SHA-256 and size; the app refuses a download that does not match.
  - Upload the installer files first and manifest.json last, so devices never see a manifest pointing at a missing file.

.PARAMETER Notes
  One line shown to users in the app, e.g. "E-wallet fixes and faster search".

.PARAMETER MinVersion
  Optional. Devices older than this are told the update is required (they can still sell).

.PARAMETER Platforms
  Which built installers to include (default both). A platform left out keeps its live entry.

.PARAMETER Beta
  Prepares the Beta app's update instead (docs/BETA.md): its own installers, artifacts\updates-beta and pos-beta address.

.EXAMPLE
  .\build\updates\New-UpdateManifest.ps1 -Notes "E-wallet fixes"
#>
[CmdletBinding()]
param(
    [string] $Notes = '',
    [string] $MinVersion = '',
    [string] $BaseUrl = '',
    [ValidateSet('android', 'windows')]
    [string[]] $Platforms = @('android', 'windows'),
    [switch] $Offline,
    [switch] $Beta
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot   = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$appProject = Join-Path $repoRoot 'src\Clients\UniversalPOS.App\UniversalPOS.App.csproj'
$outDir     = Join-Path $repoRoot $(if ($Beta) { 'artifacts\updates-beta' } else { 'artifacts\updates' })
$filePrefix = if ($Beta) { 'TindahanMateBeta' } else { 'TindahanMatePOS' }
if (-not $BaseUrl) { $BaseUrl = "https://$(if ($Beta) { 'pos-beta' } else { 'pos' }).fourseventechnology.com/updates/" }
if (-not $BaseUrl.EndsWith('/')) { $BaseUrl += '/' }

[xml] $csproj = Get-Content $appProject
$version = $csproj.SelectSingleNode('//ApplicationDisplayVersion').InnerText.Trim()

$candidates = [ordered]@{
    android = Join-Path $repoRoot "artifacts\android\$filePrefix-$version-android.apk"
    windows = Join-Path $repoRoot "artifacts\windows\$filePrefix-Setup-$version-win-x64.exe"
}

# Start from the live manifest so the platform not built this time keeps its entry.
$releases = [ordered]@{}
if (-not $Offline) {
    try {
        [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
        $live = Invoke-WebRequest -Uri ($BaseUrl + 'manifest.json') -UseBasicParsing -Headers @{ 'Cache-Control' = 'no-cache' } -TimeoutSec 20
        $current = $live.Content | ConvertFrom-Json
        if ($current.schema -eq 1 -and $current.releases) {
            foreach ($p in $current.releases.PSObject.Properties) { $releases[$p.Name] = $p.Value }
            Write-Host "Read the live manifest ($(@($releases.Keys) -join ', '))."
        }
    } catch {
        Write-Host "No live manifest yet (first release, or offline): starting a new one." -ForegroundColor Yellow
    }
}

if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
New-Item -ItemType Directory -Path $outDir | Out-Null

$built = @()
foreach ($platform in $candidates.Keys) {
    if ($Platforms -notcontains $platform) { continue }
    $file = $candidates[$platform]
    if (-not (Test-Path $file)) { continue }
    $name = Split-Path $file -Leaf
    Copy-Item $file (Join-Path $outDir $name)
    $entry = [ordered]@{
        version     = $version
        file        = $name
        sha256      = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
        size        = (Get-Item $file).Length
        minVersion  = $(if ($MinVersion) { $MinVersion } else { $null })
        notes       = $(if ($Notes) { $Notes } else { $null })
        publishedAt = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ')
    }
    $releases[$platform] = $entry
    $built += "$platform -> $name"
}

if ($built.Count -eq 0) {
    throw "No installer for version $version found. Run build\android\Build-AndroidApk.ps1 and/or build\windows\Build-WindowsInstaller.ps1 first."
}

$manifest = [ordered]@{ schema = 1; releases = $releases }
$json = $manifest | ConvertTo-Json -Depth 5
# UTF-8 without BOM (Windows PowerShell 5.1's Out-File would add one).
[System.IO.File]::WriteAllText((Join-Path $outDir 'manifest.json'), $json, (New-Object System.Text.UTF8Encoding($false)))

# Web server settings for the updates folder (Hostinger runs LiteSpeed, which reads .htaccess).
$htaccess = @'
# TindahanMate POS updates (written by build/updates/New-UpdateManifest.ps1)
Options -Indexes
AddType application/vnd.android.package-archive .apk
AddType application/octet-stream .exe
<IfModule mod_headers.c>
  <Files "manifest.json">
    Header set Cache-Control "no-cache, no-store, must-revalidate"
  </Files>
</IfModule>
'@
[System.IO.File]::WriteAllText((Join-Path $outDir '.htaccess'), $htaccess.Replace("`r`n", "`n"), (New-Object System.Text.UTF8Encoding($false)))

Write-Host ""
Write-Host "Update release $version ready in $outDir" -ForegroundColor Green
$built | ForEach-Object { Write-Host "  $_" }
Write-Host ""
Write-Host "Copy to the updates folder behind $BaseUrl, in this order:"
Write-Host "  1. the installer file(s)   2. .htaccess (first time only)   3. manifest.json (last)"
Write-Host "Check: $($BaseUrl)manifest.json shows version $version."
