<#
.SYNOPSIS
  Builds the self-contained Windows server (task 4.1b): win-x64, .NET inside, web app included.
.DESCRIPTION
  Output: artifacts\windows\server (the folder the installer of task 4.1c packs). The family PC needs no .NET install.
  Our own small FFmpeg goes into its ffmpeg folder (task 4.8c): build-ffmpeg.ps1 builds it, or uses the finished and checked
  one in .local\ffmpeg. A missing or wrong FFmpeg stops the publish.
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

# FFmpeg first, so a problem with it stops the run before the long build. It does nothing when the checked program is already there.
& (Join-Path $PSScriptRoot 'build-ffmpeg.ps1')

# The web app's Release build folders are deleted too (bug of release 0.2.0). The step that turns its .dll files into .wasm files
# skips every file whose old .wasm is NEWER than the .dll, and the .dll files come from NuGet with old dates. So the .wasm files of
# an earlier, TRIMMED publish (for example check 2.4's "dotnet publish -c Release") were shipped again in 0.2.0, and the trimmed
# framework crashed every admin page. A fresh folder means every .wasm file is made again from this build.
$webApp = Join-Path $repo 'src\PhotoLibrary.Web'
foreach ($folder in 'obj\Release', 'bin\Release') {
    $path = Join-Path $webApp $folder
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}

dotnet publish (Join-Path $repo 'src\PhotoLibrary.Server') -c Release -r win-x64 --self-contained true -p:PublishTrimmed=false -o $Output --nologo
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed (exit code $LASTEXITCODE)" }

# The web app must NOT be trimmed (see PhotoLibrary.Web.csproj). Every framework file of the published web app must have exactly
# the size of the same file made by the BUILD (obj\Release\net10.0\webcil, never trimmed). A trimmed file is much smaller.
$framework = Join-Path $Output 'wwwroot\_framework'
$untrimmed = Join-Path $webApp 'obj\Release\net10.0\webcil'
$checkedFiles = 0
foreach ($file in Get-ChildItem $framework -Filter '*.wasm') {
    if ($file.Name -like 'dotnet.native*') { continue } # the runtime itself, not a .NET assembly
    $plainName = $file.Name -replace '\.[a-z0-9]{10}\.wasm$', '.wasm' # without the fingerprint
    $reference = Join-Path $untrimmed $plainName
    if (-not (Test-Path $reference)) { throw "Cannot check the web app file $($file.Name): $reference is missing." }
    if ((Get-Item $reference).Length -ne $file.Length) {
        throw "The web app is TRIMMED: $($file.Name) has $($file.Length) bytes, the untrimmed file has $((Get-Item $reference).Length). Trimming breaks the admin pages (release 0.2.0). Do not ship this build."
    }
    $checkedFiles++
}
if ($checkedFiles -lt 50) { throw "Only $checkedFiles web app framework files were found in $framework; expected many more." }
Write-Host "Web app: $checkedFiles framework files checked, none is trimmed."


# Files that are for developers only (the Blazor debug helper, the dev settings that point at .devdata, the ID of the test library) stay
# out of the installer.
foreach ($name in 'BlazorDebugProxy', 'appsettings.Development.json', 'config.development.json') {
    $path = Join-Path $Output $name
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}
& (Join-Path $PSScriptRoot 'assert-no-dev-files.ps1') -Folder $Output
$exe = Join-Path $Output 'PhotoLibrary.Server.exe'
if (-not (Test-Path $exe)) { throw "Publish finished but $exe is missing." }
# FFmpeg in its own folder next to the server: the server looks there (FfmpegLocator), so the Windows service finds it with no
# setting and no PATH. The notice and our build script come from deploy\ffmpeg, so they are always the current text.
$pins = Get-Content (Join-Path $repo 'deploy\ffmpeg\ffmpeg.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$built = Join-Path $repo ".local\ffmpeg\$($pins.version)"
$ffmpeg = Join-Path $Output 'ffmpeg'
New-Item -ItemType Directory (Join-Path $ffmpeg 'source') -Force | Out-Null
Copy-Item (Join-Path $built 'ffmpeg.exe') $ffmpeg
Copy-Item (Join-Path $built 'licenses') $ffmpeg -Recurse
Copy-Item (Join-Path $built "source\ffmpeg-$($pins.version).tar.xz") (Join-Path $ffmpeg 'source')
Copy-Item (Join-Path $repo 'deploy\ffmpeg\build.sh') (Join-Path $ffmpeg 'source')
Copy-Item (Join-Path $repo 'deploy\ffmpeg\NOTICE.txt') $ffmpeg
& (Join-Path $PSScriptRoot 'assert-ffmpeg-folder.ps1') -Folder $ffmpeg

$bytes = (Get-ChildItem $Output -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Published to {0} ({1:N1} MB, version {2})" -f $Output, ($bytes / 1MB), (Get-Item $exe).VersionInfo.ProductVersion)
