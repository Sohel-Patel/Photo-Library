<#
.SYNOPSIS
  Makes the release folder for a USB stick (task 4.4b): artifacts\release\<version>.
.DESCRIPTION
  One run does everything, in this order, and stops with a clear message at the first problem:
    1. Checks (fast, before any build): the signing variables, the release key's fingerprint, and the version rules.
    2. publish.ps1            -> the self-contained Windows server (it stops when the web app is trimmed)
    2b. Gate: check 4.6 Part A (the admin's and the members' web pages) on THAT published exe (PL_SERVER_EXE), on its own small
        temporary server. Release 0.2.0 passed every check on the Debug build and still crashed every admin page when published.
        Then check 4.1 Part A: the published exe finds its own FFmpeg (no FFmpeg on its PATH) and makes a video's picture.
    3. build-installer.ps1    -> PhotoLibrary-Setup-<version>.exe
    4. dotnet build (Release, apk) -> the signed phone app, then checks that the APK is signed with the release key
    5. Copies the installer, the APK and README.md into artifacts\release\<version> and writes SHA256SUMS.txt.
  It BUILDS and COPIES files, and runs checks 4.6 Part A and 4.1 Part A (temporary servers on this computer only, headless Chrome, everything
  deleted after). It never installs anything on a phone, never runs the installer and never touches an installed server.
  Needs: PL_ANDROID_KEYSTORE and PL_ANDROID_KEYSTORE_PASSWORD (user variables; the password is only passed to the tools through
  the variable, it is never printed or written), ANDROID_HOME, JAVA_HOME, Inno Setup 6, Google Chrome, ffmpeg and ffprobe
  on the PATH (check 4.1 makes its test video with them), and the dev login
  PL_DEV_USER / PL_DEV_PASSWORD (check 4.6 makes its own server's member with it). No Administrator.
  Run from anywhere:  powershell -ExecutionPolicy Bypass -File deploy\windows\build-release.ps1
  -CheckOnly runs only step 1 (no build): handy to see whether a release would be allowed.
#>
param(
    [switch] $CheckOnly,
    [string] $Output = ''
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path

# The release key's SHA-256 fingerprint (public information, not a secret). Decision D2 of Phase 3: the key never changes,
# because Android refuses an update that is signed with another key. A change here must be a deliberate, reviewed change.
$ExpectedKeyFingerprint = 'F3:F6:67:70:AA:88:CB:20:23:E9:46:BA:10:EC:4F:F2:57:6B:4B:D9:6F:37:1C:26:79:F8:1B:C5:B2:53:75:01'
$ExpectedPackageId = 'com.suhel.photos'
$MobileProject = Join-Path $repo 'src\PhotoLibrary.Mobile\PhotoLibrary.Mobile.csproj'

function Stop-Release([string] $Message) {
    throw "RELEASE STOPPED: $Message"
}

function Get-ProjectSetting([string] $File, [string] $Name) {
    $match = [regex]::Match((Get-Content $File -Raw), "<$Name>([^<]*)</$Name>")
    if (-not $match.Success) { return $null }
    return $match.Groups[1].Value.Trim()
}

function Normalize-Fingerprint([string] $Text) {
    return ($Text -replace '[^0-9A-Fa-f]', '').ToUpperInvariant()
}

function Get-Sha256Fingerprint([string[]] $Lines, [string] $Pattern) {
    $line = $Lines | Where-Object { $_ -match $Pattern } | Select-Object -First 1
    if (-not $line) { return $null }
    return Normalize-Fingerprint (($line -split ':', 2)[1])
}

# ---------------------------------------------------------------- 1. checks before any build

Write-Host '== 1. Checks before the build =='

# 1a. The signing variables (names only are ever shown).
if (-not $env:PL_ANDROID_KEYSTORE) {
    Stop-Release 'PL_ANDROID_KEYSTORE is not set. Set it to the full path of the release key file (developer guide, section 8.1). Without it the APK would be signed with the debug key.'
}
if (-not $env:PL_ANDROID_KEYSTORE_PASSWORD) {
    Stop-Release 'PL_ANDROID_KEYSTORE_PASSWORD is not set. Set it for this PowerShell window or as a user variable (developer guide, section 8.1). The script never asks for it, prints it or writes it.'
}
if (-not (Test-Path -LiteralPath $env:PL_ANDROID_KEYSTORE -PathType Leaf)) {
    Stop-Release 'PL_ANDROID_KEYSTORE is set, but there is no file at that path.'
}
if (-not $env:PL_DEV_USER -or -not $env:PL_DEV_PASSWORD) {
    Stop-Release 'PL_DEV_USER and PL_DEV_PASSWORD must be set: the gate (check 4.6 Part A on the published server, step 2b) needs the dev login (developer guide 3.4).'
}
if (-not $env:ANDROID_HOME) { Stop-Release 'ANDROID_HOME is not set (the Android SDK folder).' }
if (-not $env:JAVA_HOME) { Stop-Release 'JAVA_HOME is not set (the JDK folder).' }
$alias = $env:PL_ANDROID_KEY_ALIAS
if (-not $alias) { $alias = 'photolibrary' }

# 1b. The key file really holds the release key (checked now, so a wrong key stops the run BEFORE the long build).
$keytool = Join-Path $env:JAVA_HOME 'bin\keytool.exe'
if (-not (Test-Path $keytool)) { Stop-Release "keytool.exe not found in JAVA_HOME ($keytool)." }
$keyLines = @(& $keytool -list -v -keystore $env:PL_ANDROID_KEYSTORE -alias $alias '-storepass:env' PL_ANDROID_KEYSTORE_PASSWORD)
if ($LASTEXITCODE -ne 0) {
    Stop-Release "keytool could not open the key file with alias '$alias' (wrong password, wrong alias, or a damaged file)."
}
$keyFingerprint = Get-Sha256Fingerprint $keyLines '^\s*SHA256:'
if ($keyFingerprint -ne (Normalize-Fingerprint $ExpectedKeyFingerprint)) {
    Stop-Release 'The key file named by PL_ANDROID_KEYSTORE is NOT the PhotoLibrary release key (its SHA-256 fingerprint is different). An APK signed with it could not update the family phones.'
}
Write-Host 'Release key: the fingerprint matches.'

# 1c. The version rules (CLAUDE.md "Releasing an update to a family phone").
$props = Join-Path $repo 'Directory.Build.props'
$version = Get-ProjectSetting $props 'Version'
if (-not $version -or $version -notmatch '^(\d+)\.(\d+)\.(\d+)$') {
    Stop-Release "Directory.Build.props must have <Version>major.minor.patch</Version> (found '$version')."
}
$majorMinor = "$($Matches[1]).$($Matches[2])"

$codeText = Get-ProjectSetting $MobileProject 'ApplicationVersion'
$displayVersion = Get-ProjectSetting $MobileProject 'ApplicationDisplayVersion'
$code = 0
if (-not $codeText -or -not [int]::TryParse($codeText, [ref] $code) -or $code -lt 1) {
    Stop-Release "ApplicationVersion in PhotoLibrary.Mobile.csproj must be a whole number of 1 or more (found '$codeText')."
}
if ($displayVersion -ne $majorMinor) {
    Stop-Release "ApplicationDisplayVersion in PhotoLibrary.Mobile.csproj is '$displayVersion', but Version $version in Directory.Build.props needs '$majorMinor' (the first two numbers)."
}

# Earlier releases are git tags v<version>. Android only installs a HIGHER version code and never lets it go down, so the code
# must be higher than the code of every earlier release; a tag of THIS version must have the same code (same release, rebuilt).
$git = Get-Command git -ErrorAction SilentlyContinue
if ($git) {
    $tags = @(& git -C $repo tag --list 'v*')
    foreach ($tag in $tags) {
        $tagProject = (& git -C $repo show "${tag}:src/PhotoLibrary.Mobile/PhotoLibrary.Mobile.csproj") -join "`n"
        $tagCode = 0
        $tagMatch = [regex]::Match($tagProject, '<ApplicationVersion>(\d+)</ApplicationVersion>')
        if (-not $tagMatch.Success -or -not [int]::TryParse($tagMatch.Groups[1].Value, [ref] $tagCode)) { continue }
        if ($tag -eq "v$version") {
            if ($code -ne $tagCode) {
                Stop-Release "Git tag $tag already exists with version code $tagCode, but the project has $code. Raise Version in Directory.Build.props for a new release."
            }
        }
        elseif ($code -le $tagCode) {
            Stop-Release "Git tag $tag was released with version code $tagCode, so this release needs a HIGHER ApplicationVersion (now $code). Android never installs a lower or equal code over a newer one."
        }
    }
    $dirty = @(& git -C $repo status --porcelain)
    if ($dirty.Count -gt 0) {
        Write-Warning 'There are uncommitted changes. A release should be built from a committed state (then tag it v<version>).'
    }
}
Write-Host "Version $version, phone app $displayVersion (version code $code): the rules are met."

if ($CheckOnly) {
    Write-Host 'Checks passed (-CheckOnly: nothing was built).'
    return
}

if (-not $Output) { $Output = Join-Path $repo "artifacts\release\$version" }

# ---------------------------------------------------------------- 2. and 3. the Windows server and its installer

Write-Host '== 2. Windows server (publish.ps1) =='
& (Join-Path $PSScriptRoot 'publish.ps1')

# ---------------------------------------------------------------- 2b. the gate: the web pages on the PUBLISHED server

Write-Host '== 2b. Gate: check 4.6 Part A on the published server (PL_SERVER_EXE) =='
$publishedExe = Join-Path $repo 'artifacts\windows\server\PhotoLibrary.Server.exe'
if (-not (Test-Path $publishedExe)) { Stop-Release "publish.ps1 finished, but $publishedExe is missing." }
$savedServerExe = $env:PL_SERVER_EXE
$savedParts = $env:PL_CHECK_46_PARTS
try {
    # The check's own servers start this exe instead of the Debug build. Port 5091 is only a required option here: check 4.6
    # starts its server on a free port of its own, listening on this computer only.
    $env:PL_SERVER_EXE = $publishedExe
    $env:PL_CHECK_46_PARTS = 'A'
    dotnet run --project (Join-Path $repo 'tools\PhotoLibrary.VisualChecks') -- --server http://localhost:5091 --check 4.6
    $gateExitCode = $LASTEXITCODE
}
finally {
    $env:PL_SERVER_EXE = $savedServerExe
    $env:PL_CHECK_46_PARTS = $savedParts
}
if ($gateExitCode -ne 0) {
    Stop-Release "Check 4.6 Part A failed on the published server (exit code $gateExitCode). The screenshots are in .local\shots\4.6. Do not ship this build."
}
Write-Host 'Gate passed: check 4.6 Part A on the published server.'

# Check 4.1 Part A only: with the owner variable empty, Part B (the real installer) is skipped.
$savedOwnerPresent = $env:PL_CHECK_41_OWNER_PRESENT
try {
    $env:PL_CHECK_41_OWNER_PRESENT = ''
    dotnet run --project (Join-Path $repo 'tools\PhotoLibrary.VisualChecks') -- --server http://localhost:5091 --check 4.1
    $gateExitCode = $LASTEXITCODE
}
finally {
    $env:PL_CHECK_41_OWNER_PRESENT = $savedOwnerPresent
}
if ($gateExitCode -ne 0) {
    Stop-Release "Check 4.1 Part A failed on the published server (exit code $gateExitCode). The screenshots are in .local\shots\4.1. Do not ship this build."
}
Write-Host 'Gate passed: check 4.1 Part A on the published server.'

Write-Host '== 3. Installer (build-installer.ps1) =='
& (Join-Path $PSScriptRoot 'build-installer.ps1')
$installer = Join-Path $repo "artifacts\windows\PhotoLibrary-Setup-$version.exe"
if (-not (Test-Path $installer)) { Stop-Release "The installer $installer was not made." }

# ---------------------------------------------------------------- 4. the signed APK

Write-Host '== 4. Signed phone app (dotnet build, Release, apk) =='
$apk = Join-Path $repo 'src\PhotoLibrary.Mobile\bin\Release\net10.0-android\com.suhel.photos-Signed.apk'
# An APK of an older build must never be copied by mistake.
if (Test-Path $apk) { Remove-Item $apk -Force }
dotnet build (Join-Path $repo 'src\PhotoLibrary.Mobile') -c Release -p:AndroidPackageFormat=apk --nologo
if ($LASTEXITCODE -ne 0) { Stop-Release "The Android build failed (exit code $LASTEXITCODE)." }
if (-not (Test-Path $apk)) { Stop-Release "The Android build finished, but $apk is missing." }

$buildTools = Get-ChildItem (Join-Path $env:ANDROID_HOME 'build-tools') -Directory |
    Where-Object { Test-Path (Join-Path $_.FullName 'apksigner.bat') } |
    Sort-Object { [version]($_.Name -replace '[^0-9.].*$', '') } -Descending | Select-Object -First 1
if (-not $buildTools) { Stop-Release 'No Android build-tools with apksigner.bat found under ANDROID_HOME.' }

# The APK must be signed with the release key (the debug key would also "build").
$signerLines = @(& (Join-Path $buildTools.FullName 'apksigner.bat') verify --print-certs $apk)
if ($LASTEXITCODE -ne 0) { Stop-Release 'apksigner says the APK signature is not valid.' }
$signers = @($signerLines | Where-Object { $_ -match 'Signer #\d+ certificate SHA-256 digest:' })
if ($signers.Count -ne 1) { Stop-Release "The APK has $($signers.Count) signers; exactly one (the release key) is expected." }
$apkFingerprint = Get-Sha256Fingerprint $signers 'SHA-256 digest:'
if ($apkFingerprint -ne (Normalize-Fingerprint $ExpectedKeyFingerprint)) {
    Stop-Release 'The APK is NOT signed with the PhotoLibrary release key (probably the debug key). Do not give it to a family phone.'
}
Write-Host 'APK signature: the release key.'

# The APK's own package id and version code must be the ones of the project.
$badging = @(& (Join-Path $buildTools.FullName 'aapt2.exe') dump badging $apk)
$packageLine = $badging | Where-Object { $_ -like 'package:*' } | Select-Object -First 1
# The line has more attributes (compileSdkVersion, platformBuildVersionName...), so each one is read by its exact name.
$apkPackage = [regex]::Match($packageLine, "package: name='([^']+)'").Groups[1].Value
$apkCode = [regex]::Match($packageLine, "\bversionCode='(\d+)'").Groups[1].Value
$apkName = [regex]::Match($packageLine, "\bversionName='([^']*)'").Groups[1].Value
if (-not $apkPackage -or -not $apkCode) { Stop-Release 'Could not read the package line of the APK (aapt2 dump badging).' }
if ($apkPackage -ne $ExpectedPackageId) { Stop-Release "The APK's package id is '$apkPackage', expected '$ExpectedPackageId'." }
if ([int]$apkCode -ne $code) { Stop-Release "The APK has version code $apkCode, the project has $code." }
if ($apkName -ne $displayVersion) { Stop-Release "The APK has version name '$apkName', the project has '$displayVersion'." }

# ---------------------------------------------------------------- 5. the release folder

Write-Host "== 5. Release folder: $Output =="
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }
New-Item -ItemType Directory -Path $Output | Out-Null
Copy-Item $installer $Output
Copy-Item $apk $Output
Copy-Item (Join-Path $repo 'README.md') $Output

# SHA256SUMS.txt: "<hash>  <file name>" per line (the format of sha256sum), for every other file in the folder.
$lines = Get-ChildItem $Output -File | Where-Object { $_.Name -ne 'SHA256SUMS.txt' } | Sort-Object Name | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name
}
[System.IO.File]::WriteAllText((Join-Path $Output 'SHA256SUMS.txt'), (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))

Write-Host ''
Get-ChildItem $Output -File | Sort-Object Name | ForEach-Object { '{0,12:N0}  {1}' -f $_.Length, $_.Name }
Write-Host ''
Get-Content (Join-Path $Output 'SHA256SUMS.txt')
Write-Host ''
Write-Host "Release $version is ready in $Output. Nothing was installed anywhere; checks 4.6 Part A and 4.1 Part A passed on the published server."
