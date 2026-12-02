$ErrorActionPreference = 'Stop'
$sourcePath = Join-Path (Split-Path -Parent $PSScriptRoot) 'src/IpFinder/Services/SettingsService.cs'
$source = Get-Content -LiteralPath $sourcePath -Raw -Encoding UTF8
$match = [regex]::Match($source, '(?s)private const string ApplyScript = """\r?\n(.*?)\r?\n\s*""";')
if (-not $match.Success) { throw 'PowerShell 설정 스크립트를 찾지 못했습니다.' }
$productionScript = $match.Groups[1].Value
$tokens = $null
$parseErrors = $null
[void][Management.Automation.Language.Parser]::ParseInput($productionScript, [ref]$tokens, [ref]$parseErrors)
if ($parseErrors.Count -gt 0) { throw ($parseErrors | Out-String) }
# Replace the network boundary with mocks. No native command or network cmdlet is executed.
$start = $productionScript.IndexOf('function Run-Netsh')
$end = $productionScript.IndexOf('$nic = Get-NetAdapter')
$mockedScript = $productionScript.Substring(0,$start) + $productionScript.Substring($end)
$mockedScript = $mockedScript.Replace('exit 1', '$script:TransactionFailed = $true')

function Assert-Condition($Condition, [string]$Message) { if (-not $Condition) { throw $Message } }
function Run-Netsh([string[]]$Arguments) {
    $script:NetshCalls.Add(($Arguments -join ' '))
    if ($Arguments -contains 'source=dhcp') { $script:CurrentDhcp = 'Enabled'; $script:CurrentAddress = ''; $script:CurrentGateway = '' }
    if ($Arguments -contains 'source=static') {
        $script:CurrentDhcp = 'Disabled'
        $script:CurrentAddress = (($Arguments | Where-Object { $_ -like 'address=*' }) -replace '^address=','') -replace '/.*$',''
        $script:CurrentGateway = (($Arguments | Where-Object { $_ -like 'gateway=*' }) -replace '^gateway=','')
        if ($script:CurrentGateway -eq 'none') { $script:CurrentGateway = '' }
    }
}
function Get-NetAdapter { param($InterfaceIndex) [pscustomobject]@{ InterfaceGuid = [guid]'11111111-1111-1111-1111-111111111111' } }
function Get-NetIPInterface { param($InterfaceIndex,$AddressFamily) [pscustomobject]@{ Dhcp=$script:CurrentDhcp } }
function Get-NetIPAddress {
    param($InterfaceIndex,$AddressFamily,$IPAddress,$ErrorAction)
    if ($IPAddress) {
        if ($IPAddress -eq $script:CurrentAddress) { [pscustomobject]@{IPAddress=$IPAddress;PrefixLength=24;PrefixOrigin='Manual';AddressState= $(if($script:Duplicate){'Duplicate'}else{'Preferred'})} }
    } elseif ($script:CurrentAddress) { [pscustomobject]@{IPAddress=$script:CurrentAddress;PrefixLength=24;PrefixOrigin='Manual';AddressState='Preferred'} }
}
function Get-NetRoute {
    param($InterfaceIndex,$AddressFamily,$DestinationPrefix,$NextHop,$ErrorAction)
    if ($script:CurrentGateway -and (-not $NextHop -or $NextHop -eq $script:CurrentGateway)) { [pscustomobject]@{ NextHop=$script:CurrentGateway;RouteMetric=10 } }
}
function Get-DnsClientServerAddress { param($InterfaceIndex,$AddressFamily) [pscustomobject]@{ServerAddresses=$script:CurrentDns} }
function Get-ItemProperty { param($LiteralPath) [pscustomobject]@{NameServer='192.168.10.1'} }
function Set-DnsClientServerAddress {
    param($InterfaceIndex,$ServerAddresses,[switch]$ResetServerAddresses)
    if ($script:FailDns) { $script:FailDns=$false; throw 'mock DNS failure' }
    $script:CurrentDns = @(if ($ResetServerAddresses) { '10.0.0.1' } else { $ServerAddresses })
}
function Set-Content { param($LiteralPath,$Encoding,[Parameter(ValueFromPipeline)]$Value) process { $script:BackupSaved = $true } }
function Set-NetIPInterface { param($InterfaceIndex,$AddressFamily,$Dhcp) $script:CurrentDhcp=$Dhcp }
function Remove-NetIPAddress { param([Parameter(ValueFromPipeline)]$InputObject,[switch]$Confirm) process { $script:CurrentAddress='' } }
function New-NetRoute { param($InterfaceIndex,$DestinationPrefix,$NextHop,$RouteMetric) $script:CurrentGateway=$NextHop }

$cases = @('static','dhcp','dns-failure','duplicate')
foreach ($case in $cases) {
    $script:CurrentDhcp='Disabled'; $script:CurrentAddress='192.168.10.20'; $script:CurrentGateway='192.168.10.1'
    $script:CurrentDns=@('192.168.10.1'); $script:TransactionFailed=$false; $script:BackupSaved=$false
    $script:FailDns=($case -eq 'dns-failure'); $script:Duplicate=($case -eq 'duplicate')
    $script:NetshCalls = [Collections.Generic.List[string]]::new()
    $p=[pscustomobject]@{ Index=4;Id='11111111-1111-1111-1111-111111111111';Dhcp=($case -eq 'dhcp');Address='192.168.0.20';Mask='255.255.255.0';Gateway='192.168.0.1';Dns1='1.1.1.1';Dns2='8.8.8.8';DataDirectory=$PSScriptRoot }
    & ([scriptblock]::Create($mockedScript)) | Out-Null
    Assert-Condition $script:BackupSaved "$case : backup missing"
    if ($case -in @('dns-failure','duplicate')) {
        Assert-Condition $script:TransactionFailed "$case : failure was not reported"
        Assert-Condition ($script:CurrentAddress -eq '192.168.10.20') "$case : original IP not restored"
        Assert-Condition ($script:CurrentGateway -eq '192.168.10.1') "$case : original gateway not restored"
        Assert-Condition ($script:CurrentDns[0] -eq '192.168.10.1') "$case : original DNS not restored"
    } elseif ($case -eq 'static') {
        Assert-Condition (-not $script:TransactionFailed) 'static failed'
        Assert-Condition ($script:CurrentAddress -eq $p.Address) 'static IP mismatch'
        Assert-Condition ($script:CurrentDns.Count -eq 2) 'two DNS addresses were not applied'
    } else {
        Assert-Condition (-not $script:TransactionFailed -and $script:CurrentDhcp -eq 'Enabled') 'DHCP failed'
        Assert-Condition ($script:CurrentDns[0] -eq '10.0.0.1') 'DNS reset failed'
    }
    Write-Host "PASS settings transaction: $case"
}
Write-Host 'PowerShell syntax and 4 mocked settings transactions passed. No real adapter settings were modified.'
