<#
.SYNOPSIS
  Stops unless a folder holds everything of our own FFmpeg (task 4.8c): the pinned program, its source, the licences and the notice.
.DESCRIPTION
  publish.ps1 runs it on the folder it has just filled, build-installer.ps1 on the folder it is about to pack. So an installer
  without FFmpeg, with another ffmpeg.exe, or without what the licence asks for cannot be made by mistake.
  The version and the SHA-256 values come from deploy\ffmpeg\ffmpeg.json. It only reads.
  Run:  powershell -ExecutionPolicy Bypass -File deploy\windows\assert-ffmpeg-folder.ps1 -Folder artifacts\windows\server\ffmpeg
#>
param(
    [Parameter(Mandatory = $true)] [string] $Folder
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$pins = Get-Content (Join-Path $repo 'deploy\ffmpeg\ffmpeg.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$source = "ffmpeg-$($pins.version).tar.xz"

$needed = @(
    'ffmpeg.exe',
    'NOTICE.txt',
    "source\$source",
    'source\build.sh',
    'licenses\LICENSE.md',
    'licenses\COPYING.LGPLv2.1',
    'licenses\mingw-w64-runtime.txt',
    'licenses\mingw-w64-winpthreads.txt',
    'licenses\gcc-runtime-exception.txt',
    'licenses\gcc-GPLv3.txt'
)
foreach ($file in $needed) {
    if (-not (Test-Path -LiteralPath (Join-Path $Folder $file) -PathType Leaf)) {
        throw "FFMPEG CHECK FAILED: $file is missing in $Folder. Run deploy\windows\publish.ps1 again."
    }
}

$sourcePin = @($pins.source | Where-Object { $_.file -eq $source })[0].sha256
foreach ($pinned in @(@('ffmpeg.exe', $pins.programSha256), @("source\$source", $sourcePin))) {
    $found = (Get-FileHash -LiteralPath (Join-Path $Folder $pinned[0]) -Algorithm SHA256).Hash.ToLowerInvariant()
    if (-not $pinned[1] -or $found -ne $pinned[1]) {
        throw "FFMPEG CHECK FAILED: $($pinned[0]) in $Folder has SHA-256 $found, but deploy\ffmpeg\ffmpeg.json pins '$($pinned[1])'."
    }
}

Write-Host "FFmpeg $($pins.version): program and source have the pinned SHA-256, licences and notice are there."
