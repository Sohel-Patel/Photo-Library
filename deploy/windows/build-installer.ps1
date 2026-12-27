<#
.SYNOPSIS
  Builds the Windows installer (task 4.1c): artifacts\windows\PhotoLibrary-Setup-<version>.exe.
.DESCRIPTION
  Run it AFTER publish.ps1 (or pass -Publish to run publish.ps1 first). It packs artifacts\windows\server with
  deploy\windows\PhotoLibrary.iss. The version comes from <Version> in Directory.Build.props, and the published exe must
  have the same version (so an old publish is never packed by mistake). Needs Inno Setup 6 (ISCC.exe); no Administrator.
  It only BUILDS the installer; it never runs it.
  Run from anywhere:  powershell -ExecutionPolicy Bypass -File deploy\windows\build-installer.ps1 [-Publish]
#>
param(
    [switch] $Publish,
    [string] $Source = '',
    [string] $Output = '',
    [string] $Iscc = ''
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $Source) { $Source = Join-Path $repo 'artifacts\windows\server' }
if (-not $Output) { $Output = Join-Path $repo 'artifacts\windows' }

if ($Publish) {
    & (Join-Path $PSScriptRoot 'publish.ps1') -Output $Source
}

# The ONE version number (task 4.1b).
$props = Get-Content (Join-Path $repo 'Directory.Build.props') -Raw
$match = [regex]::Match($props, '<Version>(\d+\.\d+\.\d+)</Version>')
if (-not $match.Success) { throw 'No <Version>x.y.z</Version> in Directory.Build.props.' }
$version = $match.Groups[1].Value

$exe = Join-Path $Source 'PhotoLibrary.Server.exe'
if (-not (Test-Path $exe)) { throw "$exe is missing. Run deploy\windows\publish.ps1 first (or add -Publish)." }
$exeVersion = (Get-Item $exe).VersionInfo.ProductVersion
if (-not $exeVersion.StartsWith($version)) {
    throw "The published server is version $exeVersion, but Directory.Build.props says $version. Run deploy\windows\publish.ps1 again (or add -Publish)."
}

# No installer without our FFmpeg, its source and its licences (task 4.8c).
& (Join-Path $PSScriptRoot 'assert-no-dev-files.ps1') -Folder $Source
& (Join-Path $PSScriptRoot 'assert-ffmpeg-folder.ps1') -Folder (Join-Path $Source 'ffmpeg')

# Inno Setup's compiler: -Iscc, PL_ISCC, then the usual install folders (per user and for all users).
$candidates = @(
    $Iscc,
    $env:PL_ISCC,
    (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
    (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
    (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
) | Where-Object { $_ }
$compiler = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $compiler) {
    throw 'Inno Setup 6 is not installed. Install it (no Administrator needed): winget install --id JRSoftware.InnoSetup --exact --scope user'
}

$setup = Join-Path $Output "PhotoLibrary-Setup-$version.exe"
if (Test-Path $setup) { Remove-Item $setup -Force }

& $compiler /Qp "/DAppVersion=$version" "/DSourceDir=$Source" "/DOutputDir=$Output" (Join-Path $PSScriptRoot 'PhotoLibrary.iss')
if ($LASTEXITCODE -ne 0) { throw "Inno Setup failed (exit code $LASTEXITCODE)" }
if (-not (Test-Path $setup)) { throw "Inno Setup finished but $setup is missing." }

Write-Host ("Installer: {0} ({1:N1} MB, version {2})" -f $setup, ((Get-Item $setup).Length / 1MB), $version)
