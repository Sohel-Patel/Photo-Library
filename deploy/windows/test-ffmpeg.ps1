<#
.SYNOPSIS
  The reading test of PhotoLibrary's own FFmpeg (task 4.8): can it make the picture of every kind of video we promise?
.DESCRIPTION
  1. The normal FFmpeg on the PATH (with x264, x265, libvpx) MAKES small test clips in .local\ffmpeg\reading-test.
  2. Our FFmpeg READS them with the same command as the server (FfmpegFrameReader: at 1 second, then at 0).
  3. The picture must be byte for byte the one the normal FFmpeg makes.
  With -Library, every video of that folder is read too. The folder is only read; its file list is compared before and after.

  Run from anywhere:
    powershell -ExecutionPolicy Bypass -File deploy\windows\test-ffmpeg.ps1 -Library .devdata\library
.PARAMETER Ffmpeg
  The program to test. Default: the one build-ffmpeg.ps1 made.
.PARAMETER Library
  A folder with real videos (read only).
#>
param(
    [string] $Ffmpeg = '',
    [string] $Library = ''
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$version = (Get-Content (Join-Path $repo 'deploy\ffmpeg\ffmpeg.json') -Raw -Encoding UTF8 | ConvertFrom-Json).version
if (-not $Ffmpeg) { $Ffmpeg = Join-Path $repo ".local\ffmpeg\$version\ffmpeg.exe" }
if (-not (Test-Path $Ffmpeg)) { throw "$Ffmpeg is missing. Run deploy\windows\build-ffmpeg.ps1 first." }
$normal = (Get-Command ffmpeg.exe -ErrorAction SilentlyContinue).Source
if (-not $normal) { throw 'The normal FFmpeg must be on the PATH: it makes the test clips and the pictures to compare with.' }

$work = Join-Path $repo '.local\ffmpeg\reading-test'
if (Test-Path $work) { Remove-Item $work -Recurse -Force }
New-Item -ItemType Directory $work | Out-Null

# A quiet run; returns the exit code. The messages go to a file.
function Invoke-Quiet([string] $Program, [string[]] $Arguments) {
    $line = ($Arguments | ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }) -join ' '
    $process = Start-Process $Program $line -NoNewWindow -PassThru -Wait -RedirectStandardError "$work\messages.txt"
    return $process.ExitCode
}

function New-Clip([string] $Name, [string[]] $Codec, [string] $Seconds = '3', [string] $Size = '1280x720') {
    $arguments = @('-hide_banner', '-loglevel', 'error', '-nostdin', '-y', '-f', 'lavfi', '-i', "testsrc2=size=${Size}:rate=30:duration=$Seconds") + $Codec + "$work\$Name"
    if ((Invoke-Quiet $normal $arguments) -ne 0) { throw "The clip $Name could not be made: $(Get-Content "$work\messages.txt" -Raw)" }
}

# The first box of an MP4/MOV file names its kind. FFmpeg refuses to WRITE VP9 into MOV and ProRes into MP4, but cameras and other
# programs may do it, so the kind is changed afterwards. The video inside stays the same.
function Copy-AsOtherKind([string] $From, [string] $To, [string] $Brand) {
    $bytes = [IO.File]::ReadAllBytes("$work\$From")
    if ([Text.Encoding]::ASCII.GetString($bytes, 4, 4) -ne 'ftyp') { throw "$From does not start with ftyp" }
    [Text.Encoding]::ASCII.GetBytes($Brand).CopyTo($bytes, 8)
    [IO.File]::WriteAllBytes("$work\$To", $bytes)
}

# The server's command. Returns the second at which a picture came out, or -1.
function Read-Frame([string] $Program, [string] $Video, [string] $Picture) {
    foreach ($second in 1, 0) {
        if (Test-Path $Picture) { Remove-Item $Picture -Force }
        $code = Invoke-Quiet $Program @('-hide_banner', '-loglevel', 'error', '-nostdin', '-ss', "$second", '-i', "file:$Video", '-frames:v', '1', '-an', '-sn', '-dn', '-y', $Picture)
        if ($code -eq 0 -and (Test-Path $Picture) -and (Get-Item $Picture).Length -gt 0) { return $second }
        if ($code -ne 0) { return -1 }
    }
    return -1
}

function Test-Video([string] $Video) {
    $ours = Read-Frame $Ffmpeg $Video "$work\ours.bmp"
    $message = (Get-Content "$work\messages.txt" | Select-Object -First 1)
    $other = Read-Frame $normal $Video "$work\normal.bmp"
    if ($ours -lt 0) { return "no picture ($message)" }
    if ($ours -ne $other -or (Get-FileHash "$work\ours.bmp").Hash -ne (Get-FileHash "$work\normal.bmp").Hash) { return 'DIFFERENT picture' }
    $header = [IO.File]::ReadAllBytes("$work\ours.bmp")
    return 'same picture, {0}x{1}' -f [BitConverter]::ToInt32($header, 18), [Math]::Abs([BitConverter]::ToInt32($header, 22))
}

Write-Host "Testing $Ffmpeg (SHA-256 $((Get-FileHash $Ffmpeg -Algorithm SHA256).Hash.ToLowerInvariant()))"
$h264 = '-c:v', 'libx264', '-pix_fmt', 'yuv420p'
$hevc8 = '-c:v', 'libx265', '-x265-params', 'log-level=error', '-tag:v', 'hvc1', '-pix_fmt', 'yuv420p'
$hevc10 = '-c:v', 'libx265', '-x265-params', 'log-level=error', '-tag:v', 'hvc1', '-pix_fmt', 'yuv420p10le'
$vp9 = '-c:v', 'libvpx-vp9', '-deadline', 'realtime', '-cpu-used', '8'
foreach ($kind in 'mp4', 'mov') {
    New-Clip "h264.$kind" $h264
    New-Clip "hevc-8bit.$kind" $hevc8
    New-Clip "hevc-10bit.$kind" $hevc10
}
New-Clip 'hevc-10bit-hdr.mov' ($hevc10 + @('-color_primaries', 'bt2020', '-color_trc', 'arib-std-b67', '-colorspace', 'bt2020nc'))
New-Clip 'vp9-8bit.mp4' ($vp9 + @('-pix_fmt', 'yuv420p'))
New-Clip 'vp9-10bit.mp4' ($vp9 + @('-pix_fmt', 'yuv420p10le', '-profile:v', '2'))
New-Clip 'prores-422.mov' @('-c:v', 'prores_ks', '-profile:v', 'standard', '-pix_fmt', 'yuv422p10le')
New-Clip 'prores-4444.mov' @('-c:v', 'prores_ks', '-profile:v', '4444', '-pix_fmt', 'yuva444p10le')
Copy-AsOtherKind 'vp9-8bit.mp4' 'vp9-8bit.mov' 'qt  '
Copy-AsOtherKind 'vp9-10bit.mp4' 'vp9-10bit.mov' 'qt  '
Copy-AsOtherKind 'prores-422.mov' 'prores-422.mp4' 'isom'
Copy-AsOtherKind 'prores-4444.mov' 'prores-4444.mp4' 'isom'
New-Clip 'half-a-second.mp4' $h264 '0.5'
New-Clip 'old-phone-h263.3gp' @('-c:v', 'h263') '3' '352x288'
New-Clip 'old-phone-mpeg4.3gp' @('-c:v', 'mpeg4') '3' '352x288'
foreach ($name in 'h264', 'hevc-10bit') { # filmed upright: the phone only writes a "turn it" flag
    $code = Invoke-Quiet $normal @('-hide_banner', '-loglevel', 'error', '-nostdin', '-y', '-display_rotation', '90', '-i', "$work\$name.mov", '-c', 'copy', "$work\$name-turned.mov")
    if ($code -ne 0) { throw "The turned clip $name could not be made" }
}
[IO.File]::WriteAllBytes("$work\broken.mp4", ([IO.File]::ReadAllBytes("$work\h264.mp4") | Select-Object -First 20000))

$failed = 0
foreach ($clip in Get-ChildItem $work -Include '*.mp4', '*.mov', '*.3gp' -Recurse | Sort-Object Name) {
    $result = Test-Video $clip.FullName
    $good = if ($clip.Name -eq 'broken.mp4') { $result -like 'no picture*' }
        elseif ($clip.Name -like '*-turned.mov') { $result -eq 'same picture, 720x1280' }
        else { $result -like 'same picture*' }
    if (-not $good) { $failed++ }
    Write-Host ('{0}  {1,-24} {2}' -f $(if ($good) { 'PASS' } else { 'FAIL' }), $clip.Name, $result)
}

if ($Library) {
    $folder = (Resolve-Path $Library).Path
    function Get-FileList { (Get-ChildItem $folder -Recurse -File | Sort-Object FullName | ForEach-Object { "$($_.FullName)|$($_.Length)|$($_.LastWriteTimeUtc.Ticks)" }) -join "`n" }
    $before = Get-FileList
    $videos = @(Get-ChildItem $folder -Recurse -File | Where-Object { $_.Extension -in '.mp4', '.mov', '.3gp', '.3g2', '.m4v' })
    if ($videos.Count -eq 0) { throw "There are no videos in $folder" }
    $same = 0
    foreach ($video in $videos) {
        $result = Test-Video $video.FullName
        if ($result -like 'same picture*') { $same++ } else { $failed++; Write-Host "FAIL  $($video.Name) $result" }
    }
    Write-Host "$(if ($same -eq $videos.Count) { 'PASS' } else { 'FAIL' })  library: $same of $($videos.Count) videos give the same picture"
    if ((Get-FileList) -ne $before) { throw "The files in $folder changed during the test." }
    Write-Host "PASS  library: no file was added, changed or removed"
}

if ($failed -gt 0) { throw "$failed videos failed the reading test." }
Write-Host 'The reading test passed.'
