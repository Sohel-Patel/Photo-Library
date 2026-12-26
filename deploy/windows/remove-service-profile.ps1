<#
.SYNOPSIS
  Removes the Windows profile of the service account NT SERVICE\PhotoLibrary (task 4.9c). The uninstaller runs it, as Administrator,
  after it deleted the service. Do not run it by hand while PhotoLibrary is installed.
.DESCRIPTION
  Windows makes a small profile (%SystemRoot%\ServiceProfiles\PhotoLibrary and a registry entry) when the service starts for the first time, and
  keeps it when the service is deleted. The photo library and the settings are NOT in it.
  It touches ONE profile only: the account's id AND the folder must both be the right ones. Windows' own profile function removes it, never
  a delete of the folder. Windows can keep a profile open until the next restart; then a small task removes it at the next start of
  Windows and removes itself too.
  Exit code: 0 = there is no profile (any more), 3 = it goes at the next restart, 1 = it could not be removed.
#>
$ErrorActionPreference = 'Stop'
$service = 'PhotoLibrary'
$sid = 'S-1-5-80-830115346-4072324127-3569435162-2370394304-3887710717' # Windows makes it from the service name; a test checks it
$folder = Join-Path $env:SystemRoot "ServiceProfiles\$service"
$taskName = 'PhotoLibrary profile clean-up'

function Get-ServiceProfile {
    Get-CimInstance Win32_UserProfile -Filter "SID='$sid'" | Where-Object { $_.LocalPath -eq $folder }
}

if (-not (Get-ServiceProfile)) {
    Write-Output "There is no profile of the service account."
    exit 0
}

# The service has just stopped: give Windows a moment to close the profile.
$problem = ''
for ($try = 1; $try -le 10; $try++) {
    try {
        Get-ServiceProfile | Remove-CimInstance
        if (-not (Get-ServiceProfile)) {
            Write-Output "Removed the profile $folder."
            exit 0
        }
    }
    catch { $problem = $_.Exception.Message }
    Start-Sleep -Seconds 1
}

try {
    # Runs once at the next start of Windows. If PhotoLibrary was installed again by then, the profile is in use and stays.
    $atStart = @"
if (-not (Get-Service -Name '$service' -ErrorAction SilentlyContinue)) {
    for (`$try = 1; `$try -le 10; `$try++) {
        `$old = Get-CimInstance Win32_UserProfile -Filter "SID='$sid'" | Where-Object { `$_.LocalPath -eq '$folder' }
        if (-not `$old) { break }
        try { `$old | Remove-CimInstance -ErrorAction Stop } catch { Start-Sleep -Seconds 3 }
    }
}
Unregister-ScheduledTask -TaskName '$taskName' -Confirm:`$false
"@
    $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($atStart))
    $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" `
        -Argument "-NoProfile -NonInteractive -EncodedCommand $encoded"
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask -TaskName $taskName -Action $action -Trigger (New-ScheduledTaskTrigger -AtStartup) -Settings $settings `
        -User 'SYSTEM' -RunLevel Highest -Force | Out-Null
    Write-Output "Windows still uses the profile $folder ($problem). It will be removed at the next restart."
    exit 3
}
catch {
    Write-Output "The profile $folder could not be removed: $problem $($_.Exception.Message)"
    exit 1
}
