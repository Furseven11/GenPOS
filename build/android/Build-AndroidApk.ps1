<#
.SYNOPSIS
  Builds the signed TindahanMate POS release APK for sideloading on the Z108 and other Android devices.

.DESCRIPTION
  1. Asks for the keystore password (not shown, not saved; lives only in this PowerShell process while it builds).
  2. dotnet publish -c Release for net10.0-android (trimmed, not debuggable), signed with the release keystore.
  3. Copies the APK to artifacts/android/TindahanMatePOS-<version>-android.apk and prints its SHA-256.

  Create the keystore first with New-AndroidKeystore.ps1. See docs/DEVELOPMENT.md §6.

.PARAMETER Beta
  Builds the Beta app instead (docs/BETA.md): TindahanMateBeta-<version>-android.apk, installed next to the live app.
  Signed with the same release keystore.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\android\Build-AndroidApk.ps1
#>
[CmdletBinding()]
param(
    [string] $Keystore = (Join-Path $env:USERPROFILE 'TindahanMate-keys\universalpos-release.keystore'),
    [string] $Alias = 'universalpos',
    [switch] $Beta
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot   = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$appProject = Join-Path $repoRoot 'src\Clients\UniversalPOS.App\UniversalPOS.App.csproj'
$publishDir = Join-Path $repoRoot $(if ($Beta) { 'artifacts\beta\android' } else { 'artifacts\android\publish' })
$product    = if ($Beta) { 'TindahanMate Beta' } else { 'TindahanMate POS' }
$filePrefix = if ($Beta) { 'TindahanMateBeta' } else { 'TindahanMatePOS' }
$outputDir  = Join-Path $repoRoot 'artifacts\android'

if (-not (Test-Path $Keystore)) {
    throw "Release keystore not found at $Keystore. Create it once with build\android\New-AndroidKeystore.ps1 (or pass -Keystore)."
}

[xml] $csproj = Get-Content $appProject
$version = $csproj.SelectSingleNode('//ApplicationDisplayVersion').InnerText.Trim()
$code    = $csproj.SelectSingleNode('//ApplicationVersion').InnerText.Trim()
Write-Host "$product $version (versionCode $code), signed with $Keystore" -ForegroundColor Cyan

$hadPassword = [bool] $env:UPOS_ANDROID_STORE_PASS
if (-not $hadPassword) {
    $secure = Read-Host 'Keystore password' -AsSecureString
    $env:UPOS_ANDROID_STORE_PASS = [System.Net.NetworkCredential]::new('', $secure).Password
}
try {
    # PKCS12 keystores use the same password for the key. The csproj reads both with the "env:" prefix, so the
    # password never appears on the command line or in build logs.
    $env:UPOS_ANDROID_KEY_PASS  = $env:UPOS_ANDROID_STORE_PASS
    $env:UPOS_ANDROID_KEYSTORE  = $Keystore
    $env:UPOS_ANDROID_KEY_ALIAS = $Alias

    if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
    $edition = @(if ($Beta) { '-p:Beta=true' })
    & dotnet publish $appProject -f net10.0-android -c Release -p:AndroidPackageFormat=apk @edition -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed ($LASTEXITCODE)" }
}
finally {
    if (-not $hadPassword) { Remove-Item Env:UPOS_ANDROID_STORE_PASS -ErrorAction SilentlyContinue }
    Remove-Item Env:UPOS_ANDROID_KEY_PASS -ErrorAction SilentlyContinue
}

$apk = Get-ChildItem $publishDir -Filter '*-Signed.apk' | Select-Object -First 1
if (-not $apk) { throw "No signed APK in $publishDir" }
$target = Join-Path $outputDir "$filePrefix-$version-android.apk"
New-Item -ItemType Directory -Path $outputDir -Force | Out-Null
Copy-Item $apk.FullName $target -Force

# Optional check of the signature with the SDK's apksigner (dev PC SDK at C:\Android\sdk).
$sdk = @($env:ANDROID_HOME, $env:ANDROID_SDK_ROOT, 'C:\Android\sdk') | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
$apksigner = if ($sdk) { Get-ChildItem (Join-Path $sdk 'build-tools\*\apksigner.bat') -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1 }
if ($apksigner) {
    & $apksigner.FullName verify --print-certs $target | Select-String 'Signer #1 certificate DN|SHA-256'
}

Write-Host ""
Write-Host "APK:     $target" -ForegroundColor Green
Write-Host "SHA-256: $((Get-FileHash $target -Algorithm SHA256).Hash)"
Write-Host "Install: copy to a USB stick and open it on the device, or  adb install -r `"$target`"  (-r keeps app data)."
