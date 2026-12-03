$ErrorActionPreference = 'Stop'
$source = Get-Content -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'src/IpFinder/Services/SettingsService.cs') -Raw -Encoding UTF8
$match = [regex]::Match($source, '(?s)private const string DeleteScript = """\r?\n(.*?)\r?\n\s*""";')
if (-not $match.Success) { throw 'IP 삭제 스크립트를 찾지 못했습니다.' }
$production = $match.Groups[1].Value
$tokens=$null; $parseErrors=$null
[void][Management.Automation.Language.Parser]::ParseInput($production,[ref]$tokens,[ref]$parseErrors)
if ($parseErrors.Count -gt 0) { throw ($parseErrors | Out-String) }
$mocked = $production.Replace('exit 1','$script:Failed=$true')
function Assert-Condition($Value,$Message) { if (-not $Value) { throw $Message } }
function Get-NetAdapter { param($InterfaceIndex) [pscustomobject]@{InterfaceGuid=[guid]$(if($script:WrongNic){'22222222-2222-2222-2222-222222222222'}else{'11111111-1111-1111-1111-111111111111'})} }
function Get-NetIPAddress {
    param($InterfaceIndex,$AddressFamily,$PolicyStore,$ErrorAction,$ErrorVariable)
    if ($script:QueryFailure) { throw 'query denied' }
    if ($script:EmptyThrows -and $script:Stores[$PolicyStore].Count -eq 0) { throw [Management.Automation.ErrorRecord]::new([Exception]::new('no entries'),'NotFound',[Management.Automation.ErrorCategory]::ObjectNotFound,$null) }
    foreach ($ip in $script:Stores[$PolicyStore].Keys) {
        [pscustomobject]@{IPAddress=$ip;PrefixLength=$script:Stores[$PolicyStore][$ip].Prefix;PrefixOrigin=$script:Stores[$PolicyStore][$ip].Origin;SkipAsSource=$false}
    }
}
function Get-NetIPInterface { param($InterfaceIndex,$AddressFamily) [pscustomobject]@{Dhcp=$script:Dhcp} }
function Get-DnsClientServerAddress { param($InterfaceIndex,$AddressFamily) [pscustomobject]@{ServerAddresses=@('192.168.10.1')} }
function Get-NetRoute { param($InterfaceIndex,$AddressFamily,$DestinationPrefix,$ErrorAction) [pscustomobject]@{NextHop='192.168.10.1';RouteMetric=10} }
function Set-Content { param($LiteralPath,$Encoding,[Parameter(ValueFromPipeline)]$Value) process { $script:Backup=$true } }
function Remove-NetIPAddress {
    param($InterfaceIndex,$AddressFamily,$IPAddress,$PrefixLength,$PrefixOrigin,$PolicyStore,[switch]$Confirm,$ErrorAction)
    Assert-Condition $script:Backup 'Removal ran before backup'
    Assert-Condition ($InterfaceIndex -eq 4 -and $IPAddress -eq '192.168.2.20' -and $PrefixLength -eq 24 -and $PrefixOrigin -eq 'Manual') 'Deletion must be precisely scoped'
    $script:Calls.Add($PolicyStore)
    if ($script:FailStore -eq $PolicyStore) { throw 'mock remove failed' }
    if (-not $script:Noop) {
        $script:Stores[$PolicyStore].Remove($IPAddress)
        if ($script:PersistentClearsActive -and $PolicyStore -eq 'PersistentStore') { $script:Stores.ActiveStore.Remove($IPAddress) }
    }
}

$cases=@('persistent','active-only','last-address','mixed-dhcp','dhcp-target','missing','stale-prefix','wrong-adapter','persistent-failure','active-failure','verification-failure','query-failure','empty-persistent','persistent-clears-active')
foreach ($case in $cases) {
    $script:Stores=@{ActiveStore=@{'192.168.2.20'=@{Prefix=24;Origin='Manual'};'192.168.10.20'=@{Prefix=24;Origin='Manual'}};PersistentStore=@{'192.168.2.20'=@{Prefix=24;Origin='Manual'};'192.168.10.20'=@{Prefix=24;Origin='Manual'}}}
    $script:WrongNic=$case -eq 'wrong-adapter'; $script:QueryFailure=$case -eq 'query-failure'; $script:Noop=$case -eq 'verification-failure'
    $script:EmptyThrows=$case -eq 'empty-persistent'; $script:PersistentClearsActive=$case -eq 'persistent-clears-active'
    $script:FailStore=if($case -eq 'persistent-failure'){'PersistentStore'}elseif($case -eq 'active-failure'){'ActiveStore'}else{''}
    $script:Dhcp=if($case -eq 'mixed-dhcp'){'Enabled'}else{'Disabled'}
    $script:Failed=$false; $script:Backup=$false; $script:Calls=[Collections.Generic.List[string]]::new()
    if($case -eq 'active-only'){$script:Stores.PersistentStore.Remove('192.168.2.20')}
    if($case -eq 'empty-persistent'){$script:Stores.PersistentStore=@{}}
    if($case -eq 'last-address'){foreach($store in $script:Stores.Values){$store.Remove('192.168.10.20')}}
    if($case -eq 'dhcp-target'){foreach($store in $script:Stores.Values){$store['192.168.2.20'].Origin='Dhcp'}}
    if($case -eq 'missing'){foreach($store in $script:Stores.Values){$store.Remove('192.168.2.20')}}
    if($case -eq 'stale-prefix'){$script:Stores.ActiveStore['192.168.2.20'].Prefix=25}
    $p=[pscustomobject]@{Index=4;Id='11111111-1111-1111-1111-111111111111';Address='192.168.2.20';Prefix=24;DataDirectory=$PSScriptRoot}
    try { & ([scriptblock]::Create($mocked)) | Out-Null } catch { $script:Failed=$true }
    $success=$case -in @('persistent','active-only','last-address','mixed-dhcp','empty-persistent','persistent-clears-active')
    Assert-Condition ($script:Failed -ne $success) "$case : unexpected outcome"
    if($success){Assert-Condition (-not $script:Stores.ActiveStore.ContainsKey($p.Address) -and -not $script:Stores.PersistentStore.ContainsKey($p.Address)) "$case : selected address remains"}
    if($case -ne 'last-address'){Assert-Condition ($script:Stores.ActiveStore.ContainsKey('192.168.10.20') -and ($case -eq 'empty-persistent' -or $script:Stores.PersistentStore.ContainsKey('192.168.10.20'))) "$case : another IP was removed"}
    if($case -in @('dhcp-target','missing','stale-prefix','wrong-adapter','query-failure')){Assert-Condition ($script:Calls.Count -eq 0) "$case : guard ran after deletion"}
    if($case -eq 'active-only'){Assert-Condition ($script:Calls.Count -eq 1 -and $script:Calls[0] -eq 'ActiveStore') 'Unnecessary persistent removal'}
    if($case -eq 'active-failure'){Assert-Condition ($script:Stores.ActiveStore.ContainsKey($p.Address) -and -not $script:Stores.PersistentStore.ContainsKey($p.Address)) 'Partial failure was not represented'}
    Write-Host "PASS delete IP transaction: $case"
}
Write-Host '14 mocked IP-deletion checks passed. No real adapter settings were modified.'
