param([string]$Address = '')
$ErrorActionPreference = 'Stop'
$addresses = @(Get-NetIPAddress -AddressFamily IPv4 -AddressState Preferred |
    Where-Object { $_.IPAddress -notmatch '^(127\.|169\.254\.)' })
if (!$Address) {
    if (!$addresses.Count) { throw 'Enable your mobile hotspot or join a trusted LAN first.' }
    for ($i = 0; $i -lt $addresses.Count; $i++) {
        Write-Host "[$($i + 1)] $($addresses[$i].InterfaceAlias)  $($addresses[$i].IPAddress)"
    }
    $choice = [int](Read-Host 'Select the trusted LAN or hotspot interface number')
    if ($choice -lt 1 -or $choice -gt $addresses.Count) { throw 'Invalid interface' }
    $Address = $addresses[$choice - 1].IPAddress
}
$binary = Join-Path $PSScriptRoot 'Tenhou.Server.dll'
if (!(Test-Path -LiteralPath $binary)) { $binary = Join-Path $PSScriptRoot '../build/Tenhou.Server/Tenhou.Server.dll' }
Write-Host 'Keep this window open. Press Ctrl+C to stop.'
& dotnet $binary --config (Join-Path $PSScriptRoot 'server.json') --web-ip $Address
exit $LASTEXITCODE
