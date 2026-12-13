<#
.SYNOPSIS
  Creates the TindahanMate POS Android release keystore, once, OUTSIDE the repository.

.DESCRIPTION
  Every APK that goes onto a business device must be signed with this one key (CLAUDE.md §4). Android refuses to
  update an app signed with a different key; the only way round that is uninstalling, which deletes the store's data.

  keytool asks for a password (twice). Choose a strong one and keep it in a password manager. Nothing is written to
  the repository, and the password is never saved by this script.

  AFTER RUNNING: copy the .keystore file to two safe places (e.g. a USB stick kept at home and a private cloud
  drive). Losing the file or the password means installed devices can never be updated again.

.EXAMPLE
  powershell -ExecutionPolicy Bypass -File build\android\New-AndroidKeystore.ps1
#>
[CmdletBinding()]
param(
    [string] $Keystore = (Join-Path $env:USERPROFILE 'TindahanMate-keys\universalpos-release.keystore'),
    [string] $Alias = 'universalpos'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$fullPath = [System.IO.Path]::GetFullPath($Keystore)
if ($fullPath.StartsWith($repoRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    throw "The keystore must not be inside the repository ($repoRoot). Choose another folder."
}
if (Test-Path $fullPath) {
    throw "A keystore already exists at $fullPath. Never replace it: devices signed with it could not be updated."
}

# keytool comes with the JDK (OpenJDK 21 on the dev PC).
$keytool = @(
    $(if ($env:JAVA_HOME) { Join-Path $env:JAVA_HOME 'bin\keytool.exe' }),
    (Get-Command 'keytool.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    (Get-ChildItem 'C:\Program Files\Microsoft\jdk-*\bin\keytool.exe', 'C:\Program Files\Eclipse Adoptium\*\bin\keytool.exe',
        'C:\Program Files\Java\*\bin\keytool.exe' -ErrorAction SilentlyContinue | Select-Object -ExpandProperty FullName)
) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $keytool) { throw "keytool.exe not found. Set JAVA_HOME to your JDK folder (e.g. C:\Program Files\Microsoft\jdk-21...)." }

New-Item -ItemType Directory -Force -Path (Split-Path $fullPath) | Out-Null
Write-Host "Creating $fullPath (alias '$Alias'). keytool will ask for a password twice." -ForegroundColor Cyan
& $keytool -genkeypair -v -storetype PKCS12 -keystore $fullPath -alias $Alias -keyalg RSA -keysize 4096 -validity 10000 `
    -dname "CN=TindahanMate POS, O=Fourseventechnology.com, C=PH"
if ($LASTEXITCODE -ne 0) { throw "keytool failed ($LASTEXITCODE)" }

Write-Host ""
Write-Host "Keystore created: $fullPath" -ForegroundColor Green
Write-Host "NOW back it up to two safe places, and keep the password in a password manager." -ForegroundColor Yellow
Write-Host "Next: build\android\Build-AndroidApk.ps1"
