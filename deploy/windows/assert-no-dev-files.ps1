<#
.SYNOPSIS
  Stops when a folder that is going to be shipped holds a file that is for developers only.
.DESCRIPTION
  publish.ps1 runs it on the folder it has just filled, build-installer.ps1 on the folder it is about to pack. Release 0.3.0 carried
  config.development.json: the random ID of the developer's test library. (No secret, and the installed server never reads it,
  but it does not belong in a release.) It only reads.
  Run:  powershell -ExecutionPolicy Bypass -File deploy\windows\assert-no-dev-files.ps1 -Folder artifacts\windows\server
#>
param(
    [Parameter(Mandatory = $true)] [string] $Folder
)

$ErrorActionPreference = 'Stop'
if (-not (Test-Path $Folder)) { throw "$Folder is missing." }
$found = @(Get-ChildItem $Folder -Recurse -Force | Where-Object { $_.Name -in 'config.development.json', 'appsettings.Development.json', 'BlazorDebugProxy' })
if ($found.Count -gt 0) {
    throw "Developer files must not be shipped: $(($found | ForEach-Object { $_.FullName }) -join ', '). Run deploy\windows\publish.ps1 again."
}
Write-Host 'No developer files in the folder.'
