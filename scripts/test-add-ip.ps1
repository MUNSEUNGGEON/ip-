$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'src/IpFinder/Services/SettingsService.cs') -Raw -Encoding UTF8
$match = [regex]::Match($source, '(?s)private const string AddScript = """\r?\n(.*?)\r?\n\s*""";')
if (-not $match.Success) { throw 'IP 추가 스크립트를 찾지 못했습니다.' }
$production = $match.Groups[1].Value
$tokens=$null; $parseErrors=$null
[void][Management.Automation.Language.Parser]::ParseInput($production,[ref]$tokens,[ref]$parseErrors)
if ($parseErrors.Count -gt 0) { throw ($parseErrors | Out-String) }
$start=$production.IndexOf('function Run-Netsh'); $end=$production.IndexOf('$nic = Get-NetAdapter')
$mocked=($production.Substring(0,$start)+$production.Substring($end)).Replace('exit 1','$script:Failed=$true')
function Assert-Condition($Value,$Message) { if (-not $Value) { throw $Message } }
function Get-NetAdapter { param($InterfaceIndex) [pscustomobject]@{InterfaceGuid=[guid]'11111111-1111-1111-1111-111111111111'} }
function Get-NetIPInterface { param($InterfaceIndex,$AddressFamily) [pscustomobject]@{Dhcp=$script:Dhcp;DadTransmits=$script:Dad} }
function Get-NetIPAddress {
    param($InterfaceIndex,$AddressFamily,$IPAddress,$ErrorAction)
    foreach ($ip in $script:Addresses.Keys) {
        if (-not $IPAddress -or $ip -eq $IPAddress) { [pscustomobject]@{IPAddress=$ip;PrefixLength=24;AddressState=$(if($script:Duplicate -and $ip -eq '192.168.2.20'){'Duplicate'}else{'Preferred'})} }
    }
}
function Get-DnsClientServerAddress { param($InterfaceIndex,$AddressFamily) [pscustomobject]@{ServerAddresses=@('192.168.10.1')} }
function Get-NetRoute { param($InterfaceIndex,$AddressFamily,$DestinationPrefix,$ErrorAction) if (-not $script:NoRoutes) { [pscustomobject]@{NextHop='192.168.10.1';RouteMetric=10} } }
function Set-Content { param($LiteralPath,$Encoding,[Parameter(ValueFromPipeline)]$Value) process {} }
function Run-Netsh([string[]]$Arguments) {
    $script:Calls.Add(($Arguments -join ' '))
    if ($Arguments -contains 'dhcpstaticipcoexistence=enabled') { if ($script:Unsupported) { throw 'unsupported' }; return }
    if ($Arguments[2] -eq 'add') {
        if ($script:CommandFailure) { throw 'add command failed' }
        Assert-Condition ($Arguments -contains 'store=persistent') 'Addition must persist after reboot'
        Assert-Condition (-not ($Arguments | Where-Object { $_ -like 'gateway=*' })) 'Addition must not change gateway'
        $script:Addresses['192.168.2.20']=$true
    } elseif ($Arguments[2] -eq 'delete') { $script:Addresses.Remove('192.168.2.20') }
    else { throw 'Replacement command is forbidden in add mode' }
}

$cases=@('static','dhcp','duplicate','already-local','dad-disabled','no-gateway','unsupported-coexistence','add-command-failure')
foreach ($case in $cases) {
    $script:Addresses=@{'192.168.10.20'=$true;'192.168.10.21'=$true}
    $script:Dhcp=if ($case -in @('dhcp','unsupported-coexistence')) {'Enabled'} else {'Disabled'}
    $script:Dad=if($case -eq 'dad-disabled'){0}else{1}
    $script:Duplicate=$case -eq 'duplicate'; $script:NoRoutes=$case -eq 'no-gateway'
    $script:Unsupported=$case -eq 'unsupported-coexistence'; $script:CommandFailure=$case -eq 'add-command-failure'
    $script:Failed=$false; $script:Calls=[Collections.Generic.List[string]]::new()
    if($case -eq 'already-local'){$script:Addresses['192.168.2.20']=$true}
    $p=[pscustomobject]@{Index=4;Id='11111111-1111-1111-1111-111111111111';Address='192.168.2.20';Mask='255.255.255.0';DataDirectory=$PSScriptRoot}
    try { & ([scriptblock]::Create($mocked)) | Out-Null } catch { $script:Failed=$true }
    $success=$case -in @('static','dhcp','no-gateway')
    Assert-Condition ($script:Failed -ne $success) "$case : unexpected transaction outcome"
    Assert-Condition ($script:Addresses.ContainsKey('192.168.10.20') -and $script:Addresses.ContainsKey('192.168.10.21')) "$case : original addresses were removed"
    Assert-Condition ($script:Addresses.ContainsKey('192.168.2.20') -eq ($success -or $case -eq 'already-local')) "$case : wrong added-address cleanup"
    Assert-Condition (-not ($script:Calls | Where-Object { $_ -like '*set address*' -or $_ -like '*dns*' -or $_ -like '*source=dhcp*' })) "$case : existing settings were overwritten"
    if ($case -eq 'dhcp') { Assert-Condition ($script:Calls[0] -like '*dhcpstaticipcoexistence=enabled*') 'DHCP coexistence must be enabled before addition' }
    if ($case -in @('already-local','dad-disabled')) { Assert-Condition ($script:Calls.Count -eq 0) "$case : guard ran too late" }
    Write-Host "PASS add IP transaction: $case"
}
Write-Host '8 mocked IP-addition checks passed. No real adapter settings were modified.'
