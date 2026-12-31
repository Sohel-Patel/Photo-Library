# Check 4.9 Part B (task 4.9f): gives THIS PC another address on the home network for a few minutes, and puts everything back.
# Started by the check as Administrator (one prompt). Never run it by hand, and never on the PC with the family's server.
#
# It does only these fixed things: (1) two firewall rules with one name for the check's own server program (the announcement, and TCP for its
# ports), with the same limits as the installer's rules; (2) a fixed address instead of the automatic one (DHCP); (3) back to automatic; (4) the rules are removed. The check says WHEN with empty
# files in -Folder (change, back, end). If the check ends, crashes or takes too long, everything is put back without being asked.
param(
    [Parameter(Mandatory)][int]$InterfaceIndex,
    [Parameter(Mandatory)][string]$TestAddress,
    [Parameter(Mandatory)][string]$ServerProgram,
    [Parameter(Mandatory)][string]$Folder,
    [Parameter(Mandatory)][int]$CheckProcessId,
    [int]$MaxMinutes = 30,
    [int]$MaxMinutesChanged = 12,
    [switch]$NextToInstalledServer # only with the owner's one-run switch (InstalledServerKeeper): the installed server keeps running and is not touched
)

$ErrorActionPreference = 'Stop'
$ruleName = 'PhotoLibrary check 4.9 discovery'
$started = Get-Date
$changed = $false
$ruleMade = $false
$before = $null

function Write-Note([string]$Name, [string]$Text) {
    [IO.File]::WriteAllText((Join-Path $Folder "$Name.tmp"), $Text)
    Move-Item -Force (Join-Path $Folder "$Name.tmp") (Join-Path $Folder $Name) # the check never sees half a file
}

function Test-Note([string]$Name) { Test-Path (Join-Path $Folder $Name) }

function Read-Address {
    $address = @(Get-NetIPAddress -InterfaceIndex $InterfaceIndex -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.AddressState -eq 'Preferred' })
    if ($address.Count -ne 1) { return $null }
    [pscustomobject]@{
        Address = $address[0].IPAddress
        Prefix  = $address[0].PrefixLength
        Dhcp    = "$((Get-NetIPInterface -InterfaceIndex $InterfaceIndex -AddressFamily IPv4).Dhcp)"
        Gateway = "$(@(Get-NetRoute -InterfaceIndex $InterfaceIndex -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue).NextHop)"
        Dns     = @((Get-DnsClientServerAddress -InterfaceIndex $InterfaceIndex -AddressFamily IPv4).ServerAddresses) -join ','
    }
}

function Invoke-Netsh([string[]]$Arguments) {
    $said = & netsh.exe @Arguments
    if ($LASTEXITCODE -ne 0) { throw "netsh $($Arguments -join ' '): $said" }
}

# Waits for a file from the check. False: the check is gone, or it took too long.
function Wait-Note([string]$Name, [datetime]$Until) {
    while (-not (Test-Note $Name)) {
        if ((Test-Note 'end') -or (Get-Date) -gt $Until -or -not (Get-Process -Id $CheckProcessId -ErrorAction SilentlyContinue)) { return $false }
        Start-Sleep -Milliseconds 300
    }
    return $true
}

function Restore-Address {
    Invoke-Netsh @('interface', 'ipv4', 'set', 'address', "name=$InterfaceIndex", 'source=dhcp')
    Invoke-Netsh @('interface', 'ipv4', 'set', 'dnsservers', "name=$InterfaceIndex", 'source=dhcp')
    $until = (Get-Date).AddSeconds(60)
    do {
        Start-Sleep -Milliseconds 500
        $now = Read-Address
    } until (($now -and $now.Dhcp -eq 'Enabled' -and $now.Address -ne $TestAddress -and $now.Gateway) -or (Get-Date) -gt $until)
    return $now
}

try {
    # The PC with the family's real server is never touched, unless the owner allowed it for today's run.
    if (-not $NextToInstalledServer -and ((Get-Service -Name 'PhotoLibrary' -ErrorAction SilentlyContinue) -or (Test-Path (Join-Path $env:ProgramData 'PhotoLibrary\config.json')))) {
        throw 'This PC has a real PhotoLibrary installation.'
    }

    $before = Read-Address
    if (-not $before -or $before.Dhcp -ne 'Enabled' -or -not $before.Gateway) { throw 'This network adapter does not get its address automatically (DHCP), so the check could not put it back exactly.' }
    if ((Get-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$((Get-NetAdapter -InterfaceIndex $InterfaceIndex).InterfaceGuid)").NameServer) { throw 'This network adapter has DNS servers typed by hand, so the check could not put it back exactly.' }
    if ($before.Prefix -ne 24) { throw "The home network is not a usual one (/$($before.Prefix))." }
    $network = $before.Address.Substring(0, $before.Address.LastIndexOf('.') + 1)
    $last = 0
    if (-not $TestAddress.StartsWith($network) -or -not [int]::TryParse($TestAddress.Substring($network.Length), [ref]$last) -or $last -lt 2 -or $last -gt 254 -or $TestAddress -eq $before.Address -or $TestAddress -eq $before.Gateway) { throw 'The test address does not fit this network.' }
    if ((Get-NetConnectionProfile -InterfaceIndex $InterfaceIndex).NetworkCategory -ne 'Private') { throw 'Windows does not call this network Private.' }
    if (Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue) { Remove-NetFirewallRule -DisplayName $ruleName } # of a run that was killed

    New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol UDP -LocalPort 5353 -Program $ServerProgram -Action Allow -Profile Private -RemoteAddress LocalSubnet | Out-Null
    $ruleMade = $true
    New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol TCP -Program $ServerProgram -Action Allow -Profile Private -RemoteAddress LocalSubnet | Out-Null
    Write-Note 'ready' ($before | ConvertTo-Json -Compress)

    if (Wait-Note 'change' $started.AddMinutes($MaxMinutes)) {
        $changed = $true # before the change: a half-made one is put back too
        Invoke-Netsh @('interface', 'ipv4', 'set', 'address', "name=$InterfaceIndex", 'source=static', "address=$TestAddress", 'mask=255.255.255.0', "gateway=$($before.Gateway)")
        $first = $true
        foreach ($dns in $before.Dns -split ',' | Where-Object { $_ }) {
            if ($first) { Invoke-Netsh @('interface', 'ipv4', 'set', 'dnsservers', "name=$InterfaceIndex", 'source=static', "address=$dns", 'register=none', 'validate=no') }
            else { Invoke-Netsh @('interface', 'ipv4', 'add', 'dnsservers', "name=$InterfaceIndex", "address=$dns", 'validate=no') }
            $first = $false
        }
        Write-Note 'changed' $TestAddress

        [void](Wait-Note 'back' (Get-Date).AddMinutes($MaxMinutesChanged))
        $now = Restore-Address
        $changed = $false
        Write-Note 'restored' ($now | ConvertTo-Json -Compress)
        [void](Wait-Note 'end' $started.AddMinutes($MaxMinutes)) # the phone looks for the server a second time: the rule stays until then
    }
}
catch {
    Write-Note 'error' "$_"
}
finally {
    $problems = @()
    if ($changed) { try { [void](Restore-Address) } catch { $problems += "$_" } }
    if ($ruleMade) { try { Remove-NetFirewallRule -DisplayName $ruleName } catch { $problems += "$_" } }
    $after = Read-Address
    Write-Note 'done' ([pscustomobject]@{ Before = $before; After = $after; Rules = @(Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue).Count; Problems = ($problems -join ' | ') } | ConvertTo-Json -Compress -Depth 4)
}
