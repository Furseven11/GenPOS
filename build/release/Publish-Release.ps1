<#
.SYNOPSIS
  One command for a TindahanMate POS release: bump the version, build the APK and/or Windows setup, write
  manifest.json, upload everything to the updates folder over an ENCRYPTED connection, and check it over HTTPS.

.DESCRIPTION
  Steps (each can be skipped, see the switches):
    1. Safety checks: clean git tree, version newer than the one on the server.
    2. -Version X.Y.Z: sets ApplicationDisplayVersion and adds 1 to ApplicationVersion in the app's csproj.
    3. Builds Android first (asks for the keystore password once, at the start), then Windows.
    4. build\updates\New-UpdateManifest.ps1 writes artifacts\updates (installers, manifest.json, .htaccess),
       then every SHA-256 in manifest.json is re-checked against the files on disk.
    5. Uploads with WinSCP (free): installers first, then .htaccess, manifest.json LAST. Each file goes up under a
       temporary name and is renamed when complete, so no device ever downloads half a file.
    6. Downloads manifest.json and each new installer back over https://pos.fourseventechnology.com/updates/ and
       compares the SHA-256, so you know devices will get exactly what you built.

  Security (see docs/DEVELOPMENT.md section 6d):
    - Only FTPS (FTP over explicit TLS) or SFTP. Plain FTP is never used; if the server will not encrypt, the
      script stops.
    - The server's certificate / host key fingerprint is pinned at -Setup. If it ever changes, the upload stops
      (possible interception, or Hostinger renewed the certificate: check, then run -Setup again).
    - Use a separate Hostinger FTP account whose Directory is only the updates folder, so this password cannot
      touch the website or anything else.
    - The password is asked at run time, or saved encrypted with Windows DPAPI under your Windows user
      (%APPDATA%\TindahanMate\release). It is never in the repo, the command line, a log or the console.

  Needs: WinSCP (winget install --id WinSCP.WinSCP -e) plus what the build scripts need.

  Beta first (docs/BETA.md): -Beta builds the Beta app and never uploads to Hostinger. After testing it, run the same
  command without -Beta from the same commit.

.PARAMETER SendTo
  Your sign-in on the store's own server, e.g. posadmin@192.168.1.78. Copies the files there with SSH instead of
  Hostinger: the Beta release to the Beta updates folder, a live release (it asks first) to the live one. SSH asks for its
  key's passphrase, the server for the sudo password.

.EXAMPLE
  .\build\release\Publish-Release.ps1 -Beta -Version 0.31.0 -Notes "Try the new reports" -SendTo posadmin@192.168.1.78
  The Beta app, built and offered to the devices that have it.

.EXAMPLE
  .\build\release\Publish-Release.ps1 -Setup
  One time: enter the FTP account details, confirm the server fingerprint, test the connection.

.EXAMPLE
  .\build\release\Publish-Release.ps1 -Version 0.16.0 -Notes "Faster search and e-wallet fixes"
  A normal release of both platforms.

.EXAMPLE
  .\build\release\Publish-Release.ps1 -Platform windows -Notes "Windows printer fix" -SkipBuild
  Upload a Windows setup that is already built for the current version.
#>
[CmdletBinding()]
param(
    [string] $Notes = '',
    [string] $Version = '',
    [ValidateSet('both', 'android', 'windows')]
    [string] $Platform = 'both',
    [string] $MinVersion = '',
    [switch] $SkipBuild,
    [switch] $NoUpload,
    [switch] $SkipDownloadCheck,
    [switch] $RemoveOld,
    [switch] $Setup,
    [switch] $ForgetPassword,
    [switch] $AllowDirty,
    [switch] $Force,
    [switch] $Beta,
    [ValidatePattern('^$|^[A-Za-z0-9._-]+@[A-Za-z0-9.-]+$')]
    [string] $SendTo = '',
    [string] $BaseUrl = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is very slow on PowerShell 5.1 with its progress bar.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$repoRoot   = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$appProject = Join-Path $repoRoot 'src\Clients\UniversalPOS.App\UniversalPOS.App.csproj'
$updatesDir = Join-Path $repoRoot $(if ($Beta) { 'artifacts\updates-beta' } else { 'artifacts\updates' })
$configDir  = Join-Path $env:APPDATA 'TindahanMate\release'
$configFile = Join-Path $configDir 'upload.json'
$secretFile = Join-Path $configDir 'upload.secret'
$liveUrl = 'https://pos.fourseventechnology.com/updates/'
$betaUrl = 'https://pos-beta.fourseventechnology.com/updates/'
if (-not $BaseUrl) { $BaseUrl = if ($Beta) { $betaUrl } else { $liveUrl } }
if (-not $BaseUrl.EndsWith('/')) { $BaseUrl += '/' }
if (-not $BaseUrl.StartsWith('https://')) { throw "BaseUrl must be https:// (devices refuse anything else)." }

function Write-Step([string] $text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }

function Confirm-Yes([string] $question) {
    $answer = Read-Host "$question [y/N]"
    return ($answer -match '^(y|yes)$')
}

# ---------------------------------------------------------------- WinSCP

function Import-WinScp {
    $candidates = @(
        (Join-Path ${env:ProgramFiles(x86)} 'WinSCP\WinSCPnet.dll'),
        (Join-Path $env:ProgramFiles 'WinSCP\WinSCPnet.dll'),
        (Join-Path $env:LOCALAPPDATA 'Programs\WinSCP\WinSCPnet.dll')
    ) | Where-Object { $_ -and (Test-Path $_) }
    $dll = $candidates | Select-Object -First 1
    if (-not $dll) {
        throw "WinSCP not found. Install it (free) with:  winget install --id WinSCP.WinSCP -e   then open a new PowerShell."
    }
    Add-Type -Path $dll
}

function Read-UploadConfig {
    if (-not (Test-Path $configFile)) {
        throw "No upload settings yet. Run once:  .\build\release\Publish-Release.ps1 -Setup"
    }
    $cfg = Get-Content $configFile -Raw | ConvertFrom-Json
    if ($cfg.protocol -notin @('ftps', 'sftp')) { throw "upload.json: protocol must be ftps or sftp. Run -Setup again." }
    if (-not $cfg.fingerprint) { throw "upload.json has no pinned fingerprint. Run -Setup again." }
    return $cfg
}

function New-SessionOptions($cfg, [Security.SecureString] $password, [switch] $NoFingerprint) {
    $o = New-Object WinSCP.SessionOptions
    if ($cfg.protocol -eq 'sftp') {
        $o.Protocol = [WinSCP.Protocol]::Sftp
        if (-not $NoFingerprint) { $o.SshHostKeyFingerprint = $cfg.fingerprint }
    }
    else {
        $o.Protocol  = [WinSCP.Protocol]::Ftp
        $o.FtpSecure = [WinSCP.FtpSecure]::Explicit    # AUTH TLS before the password is sent; refused = stop.
        if (-not $NoFingerprint) { $o.TlsHostCertificateFingerprint = $cfg.fingerprint }
    }
    $o.HostName   = $cfg.host
    $o.PortNumber = [int] $cfg.port
    $o.UserName   = $cfg.user
    if ($password) { $o.SecurePassword = $password }
    $o.TimeoutInMilliseconds = 60000
    return $o
}

function Get-UploadPassword([switch] $OfferToSave) {
    if (Test-Path $secretFile) {
        try { return (Get-Content $secretFile -Raw).Trim() | ConvertTo-SecureString }   # DPAPI, this Windows user only
        catch { Write-Host "The saved password cannot be read (other Windows user?). It will be asked." -ForegroundColor Yellow }
    }
    $secure = Read-Host 'Password of the updates FTP account' -AsSecureString
    if ($OfferToSave -and (Confirm-Yes 'Save it encrypted for your Windows user so you are not asked next time?')) {
        New-Item -ItemType Directory -Path $configDir -Force | Out-Null
        ($secure | ConvertFrom-SecureString) | Set-Content $secretFile -Encoding ASCII
        Write-Host "Saved (Windows DPAPI) in $secretFile. Remove it any time with -ForgetPassword."
    }
    return $secure
}

function Open-Session($cfg, [Security.SecureString] $password) {
    $session = New-Object WinSCP.Session
    # No session log: nothing about the connection is written to disk.
    $session.add_FileTransferProgress({
        param($sender, $e)
        Write-Progress -Activity 'Uploading' -Status $e.FileName -PercentComplete ([int]($e.FileProgress * 100))
    })
    try { $session.Open((New-SessionOptions $cfg $password)) }
    catch {
        $session.Dispose()
        $msg = $_.Exception.Message
        if ($msg -match 'fingerprint|certificate|host key') {
            throw "STOPPED: the server's identity does not match the pinned fingerprint. Do not upload. If Hostinger renewed its certificate, check in hPanel / with support, then run -Setup again.`n$msg"
        }
        throw "Could not connect: $msg"
    }
    return $session
}

function Join-Remote([string] $dir, [string] $name) {
    if (-not $dir.EndsWith('/')) { $dir += '/' }
    return $dir + $name
}

# ---------------------------------------------------------------- -Setup / -ForgetPassword

if ($ForgetPassword) {
    if (Test-Path $secretFile) { Remove-Item $secretFile -Force; Write-Host "Saved password removed." }
    else { Write-Host "No saved password." }
    if (-not $Setup) { return }
}

if ($Setup) {
    Import-WinScp
    Write-Step 'Upload settings (one time). Values come from hPanel > Files > FTP Accounts (see DEVELOPMENT.md 6d).'
    $protocol = Read-Host 'Protocol: ftps (restricted FTP account, recommended) or sftp (SSH, main account) [ftps]'
    if (-not $protocol) { $protocol = 'ftps' }
    $protocol = $protocol.ToLowerInvariant()
    if ($protocol -notin @('ftps', 'sftp')) { throw "Only ftps or sftp. Plain FTP is not allowed." }
    $defaultPort = if ($protocol -eq 'sftp') { 65002 } else { 21 }
    $hostName = Read-Host 'Host (the FTP IP / hostname shown in hPanel)'
    $portText = Read-Host "Port [$defaultPort]"
    $port = if ($portText) { [int] $portText } else { $defaultPort }
    $user = Read-Host 'Username (the updates-only FTP account)'
    $remoteDir = Read-Host 'Folder on the server, as this account sees it [/]'
    if (-not $remoteDir) { $remoteDir = '/' }
    $cfg = [pscustomobject]@{ protocol = $protocol; host = $hostName.Trim(); port = $port; user = $user.Trim(); remoteDir = $remoteDir; fingerprint = '' }

    Write-Step 'Reading the server fingerprint (no password is sent for this)'
    $scan = New-Object WinSCP.Session
    try {
        try { $fp = $scan.ScanFingerprint((New-SessionOptions $cfg $null -NoFingerprint), 'SHA-256') }
        catch {
            if ($protocol -eq 'ftps') {
                throw "The server did not accept an encrypted (TLS) FTP connection: $($_.Exception.Message)`nDo NOT switch to plain FTP. Use SFTP instead (run -Setup again and choose sftp; DEVELOPMENT.md 6d)."
            }
            throw
        }
    }
    finally { $scan.Dispose() }
    Write-Host ""
    Write-Host "Server fingerprint (SHA-256): $fp" -ForegroundColor Yellow
    if ($protocol -eq 'sftp') {
        Write-Host "Compare it with hPanel > Advanced > SSH Access > host key fingerprint. Continue only if it matches."
    } else {
        Write-Host "This is the certificate of Hostinger's FTP server. Run -Setup from your own office network (not public Wi-Fi)."
        Write-Host "From now on the script refuses any server that shows a different certificate."
    }
    if (-not (Confirm-Yes 'Trust this fingerprint?')) { throw "Not trusted. Nothing was saved." }
    $cfg.fingerprint = $fp

    $password = Get-UploadPassword -OfferToSave
    Write-Step 'Testing the connection'
    $session = Open-Session $cfg $password
    try {
        $listing = $session.ListDirectory($cfg.remoteDir)
        $names = @($listing.Files | Where-Object { -not $_.IsThisDirectory -and -not $_.IsParentDirectory } | ForEach-Object { $_.Name })
        Write-Host "Connected (encrypted). Files in $($cfg.remoteDir): $(if ($names.Count) { $names -join ', ' } else { '(empty)' })"
        if ($names -notcontains 'manifest.json') {
            Write-Host "No manifest.json here. If you already uploaded releases, this is the wrong folder: check the account's Directory in hPanel (it must be the pos/updates folder)." -ForegroundColor Yellow
            if (-not (Confirm-Yes 'Is this the empty updates folder of pos.fourseventechnology.com?')) { throw "Wrong folder. Nothing was saved." }
        }
    }
    finally { $session.Dispose() }

    New-Item -ItemType Directory -Path $configDir -Force | Out-Null
    $cfg | ConvertTo-Json | Set-Content $configFile -Encoding UTF8
    Write-Host ""
    Write-Host "Saved upload settings (no password inside) to $configFile" -ForegroundColor Green
    return
}

# ---------------------------------------------------------------- Release

$platforms = if ($Platform -eq 'both') { @('android', 'windows') } else { @($Platform) }
if (-not $Notes) { $Notes = Read-Host 'Release notes (one line, shown to users)' }
if (-not $Notes) { throw "Release notes are required (-Notes)." }

Write-Step 'Safety checks'
$csprojPath = $appProject
$csprojText = [IO.File]::ReadAllText($csprojPath)
$display = [regex]::Match($csprojText, '<ApplicationDisplayVersion>([^<]+)</ApplicationDisplayVersion>')
$code    = [regex]::Match($csprojText, '<ApplicationVersion>(\d+)</ApplicationVersion>')
if (-not $display.Success -or -not $code.Success) { throw "ApplicationDisplayVersion / ApplicationVersion not found in $csprojPath" }
$currentVersion = $display.Groups[1].Value.Trim()

if (Get-Command git -ErrorAction SilentlyContinue) {
    # The csproj alone may be changed: that is a version bump from an earlier run that stopped before the upload.
    $dirty = @(& git -C $repoRoot status --porcelain) | Where-Object { $_ -and $_ -notmatch 'UniversalPOS\.App\.csproj$' }
    if ($dirty -and -not $AllowDirty) {
        $dirty | ForEach-Object { Write-Host "  $_" }
        throw "Uncommitted changes. Commit (or stash) first so every release matches a commit, or pass -AllowDirty."
    }
}

$liveManifest = $null
try {
    $resp = Invoke-WebRequest -Uri ($BaseUrl + 'manifest.json?nocache=' + [DateTime]::UtcNow.Ticks) -UseBasicParsing -Headers @{ 'Cache-Control' = 'no-cache' } -TimeoutSec 30
    $liveManifest = $resp.Content | ConvertFrom-Json
} catch {
    Write-Host "Could not read the live manifest ($($_.Exception.Message)). Treating this as the first release." -ForegroundColor Yellow
}

$newVersion = if ($Version) { $Version } else { $currentVersion }
if ($newVersion -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3 (got '$newVersion')." }
if ($Version -and ([version] $Version -le [version] $currentVersion)) { throw "-Version $Version is not newer than the csproj's $currentVersion." }
if ($liveManifest -and $liveManifest.releases) {
    foreach ($p in $platforms) {
        $prop = $liveManifest.releases.PSObject.Properties[$p]
        if ($prop -and ([version] $newVersion -le [version] $prop.Value.version)) {
            $text = "The server already has $p $($prop.Value.version); $newVersion is not newer, so devices would not be offered it."
            if (-not $Force) { throw "$text Use -Version to bump (or -Force to re-upload anyway)." }
            Write-Host $text -ForegroundColor Yellow
        }
    }
}
Write-Host "$(if ($Beta) { 'BETA release' } else { 'Release' }) $newVersion for: $($platforms -join ', ')"

if (-not $Beta) {
    # The owner's rule (Dec 26, 2026): updates are tested in the Beta app first. A reminder, not a lock.
    $tested = $null
    try {
        $r = Invoke-WebRequest -Uri ($betaUrl + 'manifest.json?nocache=' + [DateTime]::UtcNow.Ticks) -UseBasicParsing -TimeoutSec 15
        $tested = $r.Content | ConvertFrom-Json
    } catch { Write-Verbose "No Beta manifest: $($_.Exception.Message)" }
    foreach ($p in $platforms) {
        $prop = if ($tested -and $tested.releases) { $tested.releases.PSObject.Properties[$p] }
        if (-not $prop -or $prop.Value.version -ne $newVersion) {
            Write-Host "REMINDER: $newVersion for $p was not released to the Beta app first (docs/BETA.md)." -ForegroundColor Yellow
        }
    }
}

if ($Version) {
    Write-Step "Setting the app version to $Version"
    $newCode = [int] $code.Groups[1].Value + 1
    $csprojText = $csprojText.Replace($display.Value, "<ApplicationDisplayVersion>$Version</ApplicationDisplayVersion>")
    $csprojText = $csprojText.Replace($code.Value, "<ApplicationVersion>$newCode</ApplicationVersion>")
    [IO.File]::WriteAllText($csprojPath, $csprojText, (New-Object Text.UTF8Encoding($false)))
    Write-Host "ApplicationDisplayVersion $currentVersion -> $Version, ApplicationVersion -> $newCode"
    Write-Host "Commit this after the release:  git commit -am `"chore(app): version $Version ($newCode)`"" -ForegroundColor Yellow
}

if (-not $SkipBuild) {
    if ($platforms -contains 'android') {
        Write-Step 'Building the Android APK (asks for the keystore password)'
        & (Join-Path $repoRoot 'build\android\Build-AndroidApk.ps1') -Beta:$Beta
    }
    if ($platforms -contains 'windows') {
        Write-Step 'Building the Windows setup'
        & (Join-Path $repoRoot 'build\windows\Build-WindowsInstaller.ps1') -Beta:$Beta
    }
}

Write-Step 'Writing manifest.json'
& (Join-Path $repoRoot 'build\updates\New-UpdateManifest.ps1') -Notes $Notes -MinVersion $MinVersion -BaseUrl $BaseUrl -Platforms $platforms -Beta:$Beta

# Re-check every hash in the new manifest against the files we are about to upload.
$manifestPath = Join-Path $updatesDir 'manifest.json'
$manifestText = [IO.File]::ReadAllText($manifestPath)
$manifest = $manifestText | ConvertFrom-Json
$uploads = @()
foreach ($p in $platforms) {
    $entry = $manifest.releases.PSObject.Properties[$p].Value
    if ($entry.version -ne $newVersion) { throw "manifest.json has $p $($entry.version), expected $newVersion. Build first (or drop -SkipBuild)." }
    $file = Join-Path $updatesDir $entry.file
    if (-not (Test-Path $file)) { throw "Missing $file" }
    $hash = (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($hash -ne $entry.sha256 -or (Get-Item $file).Length -ne [long] $entry.size) { throw "Hash/size of $($entry.file) does not match manifest.json." }
    $uploads += [pscustomobject]@{ Platform = $p; Name = $entry.file; Path = $file; Sha256 = $hash }
}
Write-Host "Local check OK: $(($uploads | ForEach-Object { $_.Name }) -join ', ')"

if ($NoUpload -or ($Beta -and -not $SendTo)) {
    Write-Host ""
    Write-Host "Not uploaded. Files are in $updatesDir" -ForegroundColor Green
    if ($Beta) { Write-Host "To offer them to the Beta devices, add  -SkipBuild -SendTo posadmin@<server>  (docs/BETA.md)." }
    return
}

if ($SendTo) {
    if (-not (Get-Command ssh -ErrorAction SilentlyContinue) -or -not (Get-Command scp -ErrorAction SilentlyContinue)) {
        throw "ssh/scp not found. Turn on Windows Settings > System > Optional features > OpenSSH Client."
    }
    $remoteDir = if ($Beta) { '/srv/tindahanmate/beta/updates' } else { '/srv/tindahanmate/updates' }
    if (-not $Beta -and -not (Confirm-Yes "Send $newVersion to the LIVE app, for every store device?")) { throw "Not sent." }
    Write-Step "Copying to $remoteDir on the server"
    $names = @($uploads | ForEach-Object { $_.Name })
    foreach ($n in $names) { if ($n -notmatch '^[A-Za-z0-9.-]+$') { throw "Unexpected file name: $n" } }
    $drop = "tm-release-$([Guid]::NewGuid().ToString('N').Substring(0, 8))"
    & ssh $SendTo "mkdir -m 700 $drop"
    if ($LASTEXITCODE -ne 0) { throw "ssh failed ($LASTEXITCODE). Nothing was changed for the devices." }
    Push-Location $updatesDir   # plain names: scp reads the C: of a full path as a server name
    try { & scp -q @names 'manifest.json' "${SendTo}:$drop/" } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw "scp failed ($LASTEXITCODE). Nothing was changed for the devices." }
    # Installers first; manifest.json last and swapped in one move, so no device sees it before its files are there.
    $put = 'sudo install -o fursevenpos -g fursevenpos -m 644'
    $steps = @("sudo test -d $remoteDir") + @($names | ForEach-Object { "$put $drop/$_ $remoteDir/$_" }) +
        @("$put $drop/manifest.json $remoteDir/manifest.json.new", "sudo mv $remoteDir/manifest.json.new $remoteDir/manifest.json", "rm -r $drop")
    & ssh -t $SendTo ($steps -join ' && ')
    if ($LASTEXITCODE -ne 0) { throw "The server refused a step ($LASTEXITCODE). Is the $(if ($Beta) { 'Beta server installed (docs/BETA.md)' } else { 'server ready' })? The files are still in ~/$drop there." }
}
else {
Import-WinScp
$cfg = Read-UploadConfig
Write-Step "Uploading over $($cfg.protocol.ToUpperInvariant()) to $($cfg.host) (fingerprint pinned)"
$password = Get-UploadPassword
$session = Open-Session $cfg $password
try {
    $transfer = New-Object WinSCP.TransferOptions
    $transfer.TransferMode = [WinSCP.TransferMode]::Binary
    $transfer.PreserveTimestamp = $false
    $transfer.ResumeSupport.State = [WinSCP.TransferResumeSupportState]::On   # temporary name, renamed when complete

    $order = @($uploads | ForEach-Object { $_.Path }) + @((Join-Path $updatesDir '.htaccess'), $manifestPath)
    foreach ($local in $order) {
        $name = Split-Path $local -Leaf
        Write-Host "  uploading $name"
        $session.PutFiles($session.EscapeFileMask($local), (Join-Remote $cfg.remoteDir $name), $false, $transfer).Check()
    }
    Write-Progress -Activity 'Uploading' -Completed

    if ($RemoveOld) {
        $keep = @('manifest.json', '.htaccess') + @($manifest.releases.PSObject.Properties | ForEach-Object { $_.Value.file })
        $old = @($session.ListDirectory($cfg.remoteDir).Files | Where-Object {
            -not $_.IsDirectory -and $_.Name -match '^TindahanMatePOS-.*\.(apk|exe)$' -and $keep -notcontains $_.Name
        })
        if ($old.Count -eq 0) { Write-Host "No old installers to remove." }
        else {
            $old | ForEach-Object { Write-Host "  old: $($_.Name)" }
            if (Confirm-Yes "Delete these $($old.Count) old installer(s) from the server? (Not used by any device.)") {
                foreach ($f in $old) { $session.RemoveFiles($session.EscapeFileMask((Join-Remote $cfg.remoteDir $f.Name))).Check() }
                Write-Host "Removed."
            }
        }
    }
}
finally {
    $session.Dispose()
    $password = $null
}
}

Write-Step "Checking what devices will download ($BaseUrl)"
$live = $null
for ($i = 1; $i -le 4 -and -not $live; $i++) {
    try {
        $r = Invoke-WebRequest -Uri ($BaseUrl + 'manifest.json?nocache=' + [DateTime]::UtcNow.Ticks) -UseBasicParsing -Headers @{ 'Cache-Control' = 'no-cache' } -TimeoutSec 30
        $candidate = $r.Content | ConvertFrom-Json
        $ok = $true
        foreach ($u in $uploads) {
            $e = $candidate.releases.PSObject.Properties[$u.Platform]
            if (-not $e -or $e.Value.sha256 -ne $u.Sha256 -or $e.Value.version -ne $newVersion) { $ok = $false }
        }
        if ($ok) { $live = $candidate } else { Start-Sleep -Seconds 5 }
    } catch { Start-Sleep -Seconds 5 }
}
if (-not $live) { throw "The manifest at $($BaseUrl)manifest.json does not show $newVersion yet. Check it in a browser." }
Write-Host "manifest.json OK: $newVersion"

if (-not $SkipDownloadCheck) {
    foreach ($u in $uploads) {
        $tmp = Join-Path ([IO.Path]::GetTempPath()) ("tmpos-check-" + [Guid]::NewGuid().ToString('N'))
        try {
            Write-Host "  downloading $($u.Name) to compare..."
            Invoke-WebRequest -Uri ($BaseUrl + [Uri]::EscapeDataString($u.Name)) -UseBasicParsing -OutFile $tmp -TimeoutSec 900
            $h = (Get-FileHash $tmp -Algorithm SHA256).Hash.ToLowerInvariant()
            if ($h -ne $u.Sha256) { throw "$($u.Name) on the server does NOT match the build (got $h). Devices will refuse it; upload again." }
            Write-Host "  $($u.Name) OK (SHA-256 matches)"
        }
        finally { Remove-Item $tmp -Force -ErrorAction SilentlyContinue }
    }
}

Write-Host ""
Write-Host "$(if ($Beta) { 'Beta release' } else { 'Release' }) $newVersion is live. $(if ($Beta) { 'Beta devices' } else { 'Devices' }) will see it within 6 hours, or at once with Settings > App updates > Check now." -ForegroundColor Green
if ($Version) { Write-Host "Remember to commit and push the version bump." -ForegroundColor Yellow }
