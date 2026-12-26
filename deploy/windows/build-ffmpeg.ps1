<#
.SYNOPSIS
  Builds PhotoLibrary's own small FFmpeg (task 4.8a): LGPL, no other libraries, always byte for byte the same program.
.DESCRIPTION
  Output: .local\ffmpeg\<version> (ffmpeg.exe, licenses, source, NOTICE.txt). Never commit it.
  What it is built from is written in deploy\ffmpeg\ffmpeg.json: every file has a fixed SHA-256, and a different file stops the build.
  The build tool (MSYS2) lives only in .local\ffmpeg. No Administrator rights, nothing is installed on this PC.
  The downloaded files stay in .local\ffmpeg\download\<version>. Keep a copy of that folder (USB stick): with it no internet is needed.

  Run from anywhere:  powershell -ExecutionPolicy Bypass -File deploy\windows\build-ffmpeg.ps1
.PARAMETER Rebuild
  Build again, even when the finished program is already there.
.PARAMETER Twice
  Build a second time in another folder and compare the two programs (proves that the build is repeatable).
#>
param(
    [switch] $Rebuild,
    [switch] $Twice
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$recipe = Join-Path $repo 'deploy\ffmpeg'
$pins = Get-Content (Join-Path $recipe 'ffmpeg.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$version = $pins.version
$local = Join-Path $repo '.local\ffmpeg'
$download = Join-Path $local "download\$version"
$output = Join-Path $local $version
$startedAt = Get-Date

function Get-Sha256([string] $Path) { (Get-FileHash $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# True when an earlier run left the complete folder and its program is the pinned one.
function Test-FinishedProgram {
    $exe = Join-Path $output 'ffmpeg.exe'
    foreach ($needed in 'ffmpeg.exe', 'NOTICE.txt', 'licenses\COPYING.LGPLv2.1', 'licenses\mingw-w64-winpthreads.txt', 'source\build.sh', "source\ffmpeg-$version.tar.xz") {
        if (-not (Test-Path (Join-Path $output $needed))) { return $false }
    }
    return $pins.programSha256 -and (Get-Sha256 $exe) -eq $pins.programSha256
}

# One file: the copy in the download folder if its SHA-256 is right, otherwise the first server that has the right one.
function Get-PinnedFile([string] $Name, [string[]] $Urls, [string] $Sha256) {
    $path = Join-Path $download $Name
    if (Test-Path $path) {
        $found = Get-Sha256 $path
        if ($found -eq $Sha256) { return }
        throw "$path is not the pinned file (SHA-256 $found, expected $Sha256). Delete it and run this script again."
    }
    $part = "$path.part"
    foreach ($url in $Urls) {
        Write-Host "  downloading $Name"
        & curl.exe --fail --location --silent --show-error --retry 2 --output $part $url
        if ($LASTEXITCODE -ne 0) { Write-Host "  not available at $url"; continue }
        $found = Get-Sha256 $part
        if ($found -ne $Sha256) {
            Remove-Item $part -Force
            throw "$url gave a wrong file (SHA-256 $found, expected $Sha256). Nothing was built."
        }
        Move-Item $part $path
        return
    }
    if (Test-Path $part) { Remove-Item $part -Force }
    throw "$Name could not be downloaded. Copy the folder .local\ffmpeg\download\$version from the USB stick or the other PC."
}

# Runs a command inside the build tool. Its environment is empty except for these few values, so nothing of this PC gets in.
# (COMSPEC: the resource compiler starts its helper through it.)
function Invoke-Msys([string] $Root, [string] $Command) {
    & "$Root\usr\bin\env.exe" -i "SYSTEMROOT=$env:SystemRoot" "COMSPEC=$env:SystemRoot\System32\cmd.exe" 'PATH=/ucrt64/bin:/usr/bin' 'MSYSTEM=UCRT64' 'HOME=/build' 'TMP=/tmp' 'TEMP=/tmp' `
        /usr/bin/bash.exe --noprofile --norc -c $Command
    if ($LASTEXITCODE -ne 0) { throw "This step of the FFmpeg build failed (exit code $LASTEXITCODE): $Command" }
}

# Unpacks a fresh build tool, checks the signature of the source, builds, and returns the folder with the result.
function Invoke-Build([string] $FolderName) {
    $toolchain = Join-Path $local $FolderName
    if (Test-Path $toolchain) { Remove-Item $toolchain -Recurse -Force } # always a fresh one: nothing of an earlier build stays
    New-Item -ItemType Directory $toolchain | Out-Null
    Write-Host "Setting up the build tool in $toolchain ..."
    & "$env:SystemRoot\System32\tar.exe" -xf (Join-Path $download $pins.toolBase.file) -C $toolchain
    if ($LASTEXITCODE -ne 0) { throw "Unpacking $($pins.toolBase.file) failed (exit code $LASTEXITCODE)" }
    $root = Join-Path $toolchain 'msys64'
    $build = Join-Path $root 'build'
    New-Item -ItemType Directory $build, "$build\packages" | Out-Null

    # Exactly the pinned package files, never "the newest". Their SHA-256 was checked above, so pacman need not check them again.
    foreach ($package in $pins.toolPackages) { Copy-Item (Join-Path $download $package.file) "$build\packages" }
    Set-Content "$build\pacman.conf" "[options]`nArchitecture = auto`nSigLevel = Never`nLocalFileSigLevel = Never" -Encoding Ascii
    Invoke-Msys $root 'cd /build && pacman --config pacman.conf --noconfirm --noprogressbar -U packages/*.zst > packages.log 2>&1 || { tail -n 20 packages.log; exit 1; }' | Out-Host

    foreach ($file in $pins.source) { Copy-Item (Join-Path $download $file.file) $build }
    Copy-Item (Join-Path $recipe 'build.sh') $build
    $signature = Invoke-Msys $root "cd /build && gpg --batch --quiet --homedir /tmp --dearmor < ffmpeg-devel.asc > key.gpg 2> gpg.log && gpgv --keyring /build/key.gpg --status-fd 1 ffmpeg-$version.tar.xz.asc ffmpeg-$version.tar.xz 2>> gpg.log"
    if (-not ($signature | Where-Object { $_ -match "^\[GNUPG:\] VALIDSIG .*$($pins.signingKey)" })) {
        throw "The signature of ffmpeg-$version.tar.xz is not by FFmpeg's release key $($pins.signingKey)."
    }
    Write-Host "The source is signed by FFmpeg's release key."

    Invoke-Msys $root "cd /build && bash build.sh $version" | Out-Host
    return (Join-Path $build 'out')
}

# The program must be what we say it is: version, licence, no forbidden switch, needs nothing but Windows.
function Assert-Program([string] $Folder) {
    $exe = Join-Path $Folder 'ffmpeg.exe'
    $about = (& $exe -hide_banner -version) -join "`n"
    if ($about -notmatch "^ffmpeg version $([regex]::Escape($version)) ") { throw "The program is not version ${version}: $about" }
    foreach ($forbidden in '--enable-gpl', '--enable-version3', '--enable-nonfree', '--enable-lib') {
        if ($about.Contains($forbidden)) { throw "The program was built with $forbidden, which is not allowed." }
    }
    if (-not (Select-String -Path (Join-Path $Folder 'configure.log') -SimpleMatch "License: $($pins.license)" -Quiet)) {
        throw "FFmpeg does not report the licence '$($pins.license)'. See $Folder\configure.log"
    }
    foreach ($dll in Get-Content (Join-Path $Folder 'dlls.txt')) {
        $isWindows = $dll -like 'api-ms-win-crt-*' -or (Test-Path (Join-Path "$env:SystemRoot\System32" $dll))
        if (-not $isWindows) { throw "The program needs $dll, which is not part of Windows." }
    }
}

if (-not $Rebuild -and -not $Twice -and (Test-FinishedProgram)) {
    Write-Host "FFmpeg $version is already built: $output\ffmpeg.exe (SHA-256 $($pins.programSha256))"
    return
}

Write-Host "Checking the pinned files in $download ..."
New-Item -ItemType Directory $download -Force | Out-Null
foreach ($file in $pins.source) { Get-PinnedFile $file.file @($file.url) $file.sha256 }
foreach ($file in @($pins.toolBase) + $pins.toolPackages) {
    Get-PinnedFile $file.file @($pins.toolServers | ForEach-Object { "$_/$($file.folder)/$($file.file)" }) $file.sha256
}

$result = Invoke-Build 'toolchain'
Assert-Program $result
$sha256 = Get-Sha256 "$result\ffmpeg.exe"

if ($Twice) {
    $second = Invoke-Build 'toolchain-second'
    $secondSha256 = Get-Sha256 "$second\ffmpeg.exe"
    if ($secondSha256 -ne $sha256) { throw "Two builds are different: $sha256 and $secondSha256. Both are kept in $local for a look." }
    Write-Host 'Two builds in two folders are byte for byte the same.'
    Remove-Item (Join-Path $local 'toolchain-second') -Recurse -Force
}

if ($pins.programSha256 -and $sha256 -ne $pins.programSha256) {
    throw "The program is not the pinned one: SHA-256 $sha256, expected $($pins.programSha256). It is in $result. Change ffmpeg.json only when the version or the switches changed on purpose."
}

if (Test-Path $output) { Remove-Item $output -Recurse -Force }
New-Item -ItemType Directory $output, "$output\source" | Out-Null
Copy-Item "$result\ffmpeg.exe" $output
Copy-Item "$result\licenses" $output -Recurse
Copy-Item (Join-Path $recipe 'NOTICE.txt') $output
Copy-Item (Join-Path $recipe 'build.sh') "$output\source"
Copy-Item (Join-Path $download "ffmpeg-$version.tar.xz") "$output\source"

Write-Host ("FFmpeg {0} is ready after {1:N0} seconds: {2}" -f $version, ((Get-Date) - $startedAt).TotalSeconds, "$output\ffmpeg.exe")
Write-Host "SHA-256 $sha256"
if (-not $pins.programSha256) {
    Write-Host 'This SHA-256 is NOT pinned yet: run deploy\windows\test-ffmpeg.ps1, then write it as programSha256 in deploy\ffmpeg\ffmpeg.json.'
}
