param(
    [ValidateSet('A','B')][string]$Role,
    [string]$Address
)
$ErrorActionPreference = 'Stop'
if (!$Role) { $Role = Read-Host 'Laptop (A or B)' }
$Role = $Role.ToUpperInvariant()
if ($Role -notin 'A','B') { throw 'Choose A or B' }
if (!$Address) {
    Get-NetIPConfiguration | Where-Object IPv4DefaultGateway |
        Select-Object InterfaceAlias, @{Name='IPv4';Expression={$_.IPv4Address.IPAddress}} | Out-Host
    $Address = Read-Host 'IPv4 of THIS laptop (Wi-Fi)'
}
$project = Join-Path $PSScriptRoot '../SpaceBattle.Server'
dotnet run --project $project -c LaptopDemo --no-launch-profile -- --DemoRole $Role --DemoIp $Address
exit $LASTEXITCODE
