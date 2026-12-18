<#
.SYNOPSIS
  Builds the self-contained Windows server (task 4.1b): win-x64, .NET inside, web app included.
.DESCRIPTION
  Output: artifacts\windows\server (the folder the installer of task 4.1c packs). The family PC needs no .NET install.
  The version comes from ONE place: <Version> in Directory.Build.props.
  Run from anywhere:  powershell -File deploy\windows\publish.ps1
#>
param(
    [string] $Output = ''
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $Output) { $Output = Join-Path $repo 'artifacts\windows\server' }

# Start from an empty folder, so a file of an older build can never stay in the installer.
if (Test-Path $Output) { Remove-Item $Output -Recurse -Force }

dotnet publish (Join-Path $repo 'src\PhotoLibrary.Server') -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -o $Output --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)" }


# Files that are for developers only (the Blazor debug helper, the dev settings that point at .devdata) stay out of the installer.
foreach ($name in 'BlazorDebugProxy', 'appsettings.Development.json') {
    $path = Join-Path $Output $name
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}
$exe = Join-Path $Output 'PhotoLibrary.Server.exe'
if (-not (Test-Path $exe)) { throw "Publish finished but $exe is missing." }
$bytes = (Get-ChildItem $Output -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Published to {0} ({1:N1} MB, version {2})" -f $Output, ($bytes / 1MB), (Get-Item $exe).VersionInfo.ProductVersion)
