$ErrorActionPreference = 'Stop'
$identity = [Security.Principal.WindowsIdentity]::GetCurrent()
$principal = [Security.Principal.WindowsPrincipal]::new($identity)
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Please run this script in an administrator PowerShell window.'
    exit 1
}
$adapter = Get-NetAdapter -InterfaceDescription 'Realtek PCIe GbE Family Controller'
if ($adapter.InterfaceDescription -notmatch 'Realtek PCIe GbE Family Controller') {
    throw 'The Ethernet adapter is not the expected Realtek controller; no change made.'
}
Write-Host 'Restarting the Realtek Ethernet adapter...'
Restart-NetAdapter -Name $adapter.Name -Confirm:$false
Start-Sleep -Seconds 5
Get-NetAdapter -Name $adapter.Name | Format-List Name,Status,LinkSpeed,DriverVersion
Get-NetIPAddress -InterfaceAlias $adapter.Name -AddressFamily IPv4 | Format-List IPAddress,PrefixLength
Write-Host 'Checking RK3588 at 192.168.137.246...'
ping -n 4 -w 1000 192.168.137.246
Write-Host 'Recent Realtek reset events:'
Get-WinEvent -FilterHashtable @{LogName='System';ProviderName='Microsoft-Windows-NDIS';StartTime=(Get-Date).AddMinutes(-5)} -ErrorAction SilentlyContinue |
    Where-Object { $_.Id -eq 10400 -and $_.Message -match 'Realtek PCIe GbE Family Controller' } |
    Select-Object -First 3 TimeCreated,Id,Message | Format-List
