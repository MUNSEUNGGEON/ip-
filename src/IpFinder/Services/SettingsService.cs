using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using IpFinder.Core;

namespace IpFinder.Services;

public static class SettingsService
{
    public static string DataDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "IpFinder");
    private static string ProfilesPath => Path.Combine(DataDirectory, "profiles.json");
    public static List<NetworkProfile> LoadProfiles() => File.Exists(ProfilesPath)
        ? JsonSerializer.Deserialize<List<NetworkProfile>>(File.ReadAllText(ProfilesPath)) ?? [] : [];
    public static void SaveProfiles(IEnumerable<NetworkProfile> profiles)
    {
        Directory.CreateDirectory(DataDirectory);
        string temp = ProfilesPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(profiles, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, ProfilesPath, true);
    }

    public static async Task EnsureDuplicateDetectionAsync(int index, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive"); start.ArgumentList.Add("-Command");
        start.ArgumentList.Add($"$ErrorActionPreference='Stop'; (Get-NetIPInterface -InterfaceIndex {index} -AddressFamily IPv4).DadTransmits");
        using var process = Process.Start(start) ?? throw new InvalidOperationException("중복 주소 검사 설정을 확인하지 못했습니다.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        // The read-only helper may be cancelled without affecting any adapter setting.
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException) { if (!process.HasExited) process.Kill(); throw; }
        string value = (await output).Trim();
        await error;
        if (process.ExitCode != 0 || !int.TryParse(value, out int attempts))
            throw new InvalidOperationException("어댑터의 중복 주소 검사(DAD) 설정을 확인하지 못해 임시 IP 추가를 중단했습니다.");
        if (attempts < 1)
            throw new InvalidOperationException("이 어댑터는 중복 주소 검사(DAD)가 꺼져 있습니다. 주소 충돌을 방지하기 위해 임시 IP를 자동 추가하지 않습니다.");
    }

    public static Task ApplyAsync(AdapterInfo adapter, NetworkProfile profile) => ExecuteAsync(adapter, profile, ApplyScript);

    public static Task AddAsync(AdapterInfo adapter, NetworkProfile profile)
    {
        // Adding an address never applies gateway/DNS values from the replacement form.
        return ExecuteAsync(adapter, profile with { Dhcp = false, Gateway = "", Dns1 = "", Dns2 = "" }, AddScript);
    }

    public static Task DeleteAsync(AdapterInfo adapter, AdapterAddress selected)
    {
        LocalAddressDeletion.Validate(adapter, selected);
        return ExecuteAsync(adapter, new("", false, selected.Address, selected.Mask, "", "", ""), DeleteScript, false, selected.Prefix);
    }

    private static async Task ExecuteAsync(AdapterInfo adapter, NetworkProfile profile, string operationScript, bool validateProfile = true, int? expectedPrefix = null)
    {
        if (validateProfile) ProfileValidation.Validate(profile);
        if (!WindowsNetwork.IsAdministrator) throw new InvalidOperationException("IP 설정 변경에는 관리자 권한이 필요합니다. 왼쪽 아래에서 관리자 권한으로 다시 실행하세요.");
        Directory.CreateDirectory(DataDirectory);
        // The payload is JSON encoded into Base64; no user input is interpolated into PowerShell code.
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            adapter.Index, adapter.Id, profile.Dhcp, Address = profile.Address.Trim(), Mask = profile.Mask.Trim(),
            Gateway = profile.Gateway.Trim(), Dns1 = profile.Dns1.Trim(), Dns2 = profile.Dns2.Trim(), Prefix = expectedPrefix, DataDirectory
        })));
        string script = "$p = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('" + payload + "')) | ConvertFrom-Json\n" + operationScript;
        var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-EncodedCommand"); start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(script)));
        using var process = Process.Start(start) ?? throw new InvalidOperationException("설정 작업을 시작하지 못했습니다.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        // This transaction must finish (or roll back); the window cannot close while it is running.
        await process.WaitForExitAsync();
        string output = await stdout, error = await stderr;
        if (process.ExitCode != 0) throw new InvalidOperationException((output + "\n" + error).Trim());
    }

    private const string DeleteScript = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
        $nic = Get-NetAdapter -InterfaceIndex $p.Index
        if ($nic.InterfaceGuid.ToString().Trim('{}') -ne $p.Id.Trim('{}')) { throw '어댑터가 변경되었습니다. 새로 고침 후 다시 선택하세요.' }
        function Read-Addresses([string]$Store) {
            $failures = @()
            try { $items = @(Get-NetIPAddress -InterfaceIndex $p.Index -AddressFamily IPv4 -PolicyStore $Store -ErrorAction SilentlyContinue -ErrorVariable failures) }
            catch { if ($_.CategoryInfo.Category -eq [Management.Automation.ErrorCategory]::ObjectNotFound) { $items = @() } else { throw } }
            foreach ($failure in $failures) {
                if ($failure.CategoryInfo.Category -ne [Management.Automation.ErrorCategory]::ObjectNotFound) { throw $failure }
            }
            return $items
        }
        function Assert-Target($Entries) {
            foreach ($entry in $Entries) {
                if ($entry.PrefixOrigin -ne 'Manual') { throw 'DHCP 또는 자동 할당 주소는 직접 삭제할 수 없습니다.' }
                if ($entry.PrefixLength -ne $p.Prefix) { throw '선택한 IP의 마스크가 변경되었습니다. 새로 고침 후 다시 선택하세요.' }
            }
        }
        $original = @(Read-Addresses 'ActiveStore')
        $persistent = @(Read-Addresses 'PersistentStore')
        $target = @($original | Where-Object { $_.IPAddress -eq $p.Address })
        if ($target.Count -ne 1) { throw '선택한 어댑터에 해당 IP가 없습니다. 새로 고침 후 다시 선택하세요.' }
        Assert-Target $target
        Assert-Target @($persistent | Where-Object { $_.IPAddress -eq $p.Address })
        $ipif = Get-NetIPInterface -InterfaceIndex $p.Index -AddressFamily IPv4
        $dns = @((Get-DnsClientServerAddress -InterfaceIndex $p.Index -AddressFamily IPv4).ServerAddresses)
        $routes = @(Get-NetRoute -InterfaceIndex $p.Index -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Select-Object NextHop,RouteMetric)
        $backupPath = Join-Path $p.DataDirectory ('backup-delete-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '.json')
        [ordered]@{ InterfaceId=$p.Id; DeletedAddress=$p.Address; Prefix=$p.Prefix; Dhcp=$ipif.Dhcp.ToString(); Active=@($original | Select-Object IPAddress,PrefixLength,PrefixOrigin,SkipAsSource); Persistent=@($persistent | Select-Object IPAddress,PrefixLength,PrefixOrigin,SkipAsSource); Dns=$dns; Routes=$routes } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $backupPath -Encoding UTF8
        try {
            foreach ($store in @('PersistentStore','ActiveStore')) {
                $matching = @(Read-Addresses $store | Where-Object { $_.IPAddress -eq $p.Address })
                Assert-Target $matching
                if ($matching.Count -gt 0) {
                    Remove-NetIPAddress -InterfaceIndex $p.Index -AddressFamily IPv4 -IPAddress $p.Address -PrefixLength $p.Prefix -PrefixOrigin Manual -PolicyStore $store -Confirm:$false -ErrorAction Stop
                }
            }
            if (@(Read-Addresses 'ActiveStore' | Where-Object { $_.IPAddress -eq $p.Address }).Count -gt 0 -or @(Read-Addresses 'PersistentStore' | Where-Object { $_.IPAddress -eq $p.Address }).Count -gt 0) { throw '선택한 IP가 아직 남아 있습니다.' }
            $remaining = @(Read-Addresses 'ActiveStore')
            foreach ($old in $original | Where-Object { $_.IPAddress -ne $p.Address }) {
                if (-not ($remaining | Where-Object { $_.IPAddress -eq $old.IPAddress -and $_.PrefixLength -eq $old.PrefixLength })) { throw '다른 IP의 변경이 감지되었습니다.' }
            }
            if ((Get-NetIPInterface -InterfaceIndex $p.Index -AddressFamily IPv4).Dhcp -ne $ipif.Dhcp) { throw 'DHCP 상태의 변경이 감지되었습니다.' }
            $actualDns = @((Get-DnsClientServerAddress -InterfaceIndex $p.Index -AddressFamily IPv4).ServerAddresses)
            if (($actualDns -join ',') -ne ($dns -join ',')) { throw 'DNS 변경이 감지되었습니다.' }
            Write-Output ('선택 IP 삭제 완료: ' + $p.Address + '. 백업: ' + $backupPath)
        } catch {
            Write-Output ('IP 삭제 확인 필요: ' + $_.Exception.Message + "`n일부 저장소에만 반영되었을 수 있습니다. 새로 고침 후 확인하세요. 백업: " + $backupPath)
            exit 1
        }
        """;

    private const string AddScript = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
        function Run-Netsh([string[]]$Arguments) {
            $output = & "$env:SystemRoot\System32\netsh.exe" @Arguments 2>&1
            if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
        }
        $nic = Get-NetAdapter -InterfaceIndex $p.Index
        if ($nic.InterfaceGuid.ToString().Trim('{}') -ne $p.Id.Trim('{}')) { throw '어댑터가 변경되었습니다. 새로 고침 후 다시 시도하세요.' }
        if (Get-NetIPAddress -AddressFamily IPv4 -IPAddress $p.Address -ErrorAction SilentlyContinue) { throw '이 IP가 이미 내 PC에 설정되어 있습니다. 다른 주소를 입력하세요.' }
        $ipif = Get-NetIPInterface -InterfaceIndex $p.Index -AddressFamily IPv4
        if ($ipif.DadTransmits -lt 1) { throw '중복 주소 검사(DAD)가 꺼져 있어 IP 추가를 중단했습니다.' }
        $original = @(Get-NetIPAddress -InterfaceIndex $p.Index -AddressFamily IPv4)
        $dns = @((Get-DnsClientServerAddress -InterfaceIndex $p.Index -AddressFamily IPv4).ServerAddresses)
        $routes = @(Get-NetRoute -InterfaceIndex $p.Index -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Select-Object NextHop,RouteMetric)
        $backupPath = Join-Path $p.DataDirectory ('backup-add-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '.json')
        [ordered]@{ InterfaceId=$p.Id; Dhcp=$ipif.Dhcp.ToString(); Addresses=@($original | Select-Object IPAddress,PrefixLength); Dns=$dns; Routes=$routes; AddedAddress=$p.Address } | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $backupPath -Encoding UTF8
        $attempted = $false
        try {
            if ($ipif.Dhcp -eq 'Enabled') {
                Run-Netsh @('interface','ipv4','set','interface',("interface="+$p.Index),'dhcpstaticipcoexistence=enabled','store=persistent')
            }
            Run-Netsh @('interface','ipv4','add','address',("name="+$p.Index),("address="+$p.Address),("mask="+$p.Mask),'store=persistent')
            $attempted = $true
            $ready = $false
            for ($i=0; $i -lt 40; $i++) {
                Start-Sleep -Milliseconds 200
                $entry = Get-NetIPAddress -InterfaceIndex $p.Index -IPAddress $p.Address -ErrorAction SilentlyContinue
                if ($entry.AddressState -eq 'Duplicate') { throw '추가하려는 IP가 다른 장비와 중복됩니다.' }
                if ($entry.AddressState -eq 'Preferred') { $ready=$true; break }
            }
            if (-not $ready) { throw '추가한 IP가 사용 가능한 상태가 되지 않았습니다.' }
            $current = @(Get-NetIPAddress -InterfaceIndex $p.Index -AddressFamily IPv4)
            foreach ($old in $original) {
                if (-not ($current | Where-Object { $_.IPAddress -eq $old.IPAddress -and $_.PrefixLength -eq $old.PrefixLength })) { throw '기존 IP의 변경이 감지되었습니다.' }
            }
            if ((Get-NetIPInterface -InterfaceIndex $p.Index -AddressFamily IPv4).Dhcp -ne $ipif.Dhcp) { throw 'DHCP 설정의 변경이 감지되었습니다.' }
            $currentDns = @((Get-DnsClientServerAddress -InterfaceIndex $p.Index -AddressFamily IPv4).ServerAddresses)
            if (($dns -join ',') -ne ($currentDns -join ',')) { throw 'DNS 설정의 변경이 감지되었습니다.' }
            $currentRoutes = @(Get-NetRoute -InterfaceIndex $p.Index -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue | Select-Object NextHop,RouteMetric)
            $beforeRoutes = ($routes | Sort-Object NextHop,RouteMetric | ForEach-Object { "$($_.NextHop):$($_.RouteMetric)" }) -join ','
            $afterRoutes = ($currentRoutes | Sort-Object NextHop,RouteMetric | ForEach-Object { "$($_.NextHop):$($_.RouteMetric)" }) -join ','
            if ($beforeRoutes -ne $afterRoutes) { throw '기본 게이트웨이의 변경이 감지되었습니다.' }
            Write-Output ('IP 추가 완료. 기존 IP/DHCP/게이트웨이/DNS 유지. 백업: ' + $backupPath)
        } catch {
            $reason = $_.Exception.Message
            try {
                if ($attempted) {
                    Run-Netsh @('interface','ipv4','delete','address',("name="+$p.Index),("address="+$p.Address),'store=persistent')
                    if (Get-NetIPAddress -InterfaceIndex $p.Index -IPAddress $p.Address -ErrorAction SilentlyContinue) { throw '추가한 IP가 아직 남아 있습니다.' }
                } elseif (Get-NetIPAddress -InterfaceIndex $p.Index -IPAddress $p.Address -ErrorAction SilentlyContinue) {
                    throw '명령 실패 후 동일한 IP가 발견되어 자동 삭제하지 않았습니다. 어댑터 주소를 확인하세요.'
                }
                Write-Output ('IP 추가 실패: ' + $reason + "`n추가 작업을 취소했습니다. 기존 IP 삭제/교체 명령은 실행하지 않았습니다.")
            } catch { Write-Output ('IP 추가 실패: ' + $reason + "`n추가 IP 정리 확인 필요: " + $_.Exception.Message) }
            exit 1
        }
        """;

    private const string ApplyScript = """
        $ErrorActionPreference = 'Stop'
        [Console]::OutputEncoding = New-Object Text.UTF8Encoding($false)
        function Run-Netsh([string[]]$Arguments) {
            $output = & "$env:SystemRoot\System32\netsh.exe" @Arguments 2>&1
            if ($LASTEXITCODE -ne 0) { throw ($output -join "`n") }
        }
        $nic = Get-NetAdapter -InterfaceIndex $p.Index
        if ($nic.InterfaceGuid.ToString().Trim('{}') -ne $p.Id.Trim('{}')) { throw '어댑터가 변경되었습니다. 새로 고침 후 다시 시도하세요.' }
        $ipif = Get-NetIPInterface -InterfaceIndex $p.Index -AddressFamily IPv4
        $addresses = @(Get-NetIPAddress -InterfaceIndex $p.Index -AddressFamily IPv4 | Where-Object { $_.PrefixOrigin -eq 'Manual' })
        $routes = @(Get-NetRoute -InterfaceIndex $p.Index -AddressFamily IPv4 -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue)
        $dns = @((Get-DnsClientServerAddress -InterfaceIndex $p.Index -AddressFamily IPv4).ServerAddresses)
        $registry = Get-ItemProperty -LiteralPath ("HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{" + $nic.InterfaceGuid.ToString().Trim('{}') + "}")
        $staticDns = -not [string]::IsNullOrWhiteSpace($registry.NameServer)
        $backup = [ordered]@{ InterfaceIndex=$p.Index; InterfaceId=$p.Id; Dhcp=$ipif.Dhcp.ToString(); Addresses=@($addresses | Select-Object IPAddress,PrefixLength); Routes=@($routes | Select-Object NextHop,RouteMetric); Dns=$dns; StaticDns=$staticDns }
        $backupPath = Join-Path $p.DataDirectory ('backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff') + '.json')
        $backup | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $backupPath -Encoding UTF8
        function Restore-Original {
            if ($backup.Dhcp -eq 'Enabled') {
                Run-Netsh @('interface','ipv4','set','address',("name="+$p.Index),'source=dhcp')
            } elseif ($addresses.Count -gt 0) {
                $first = $addresses[0]
                Run-Netsh @('interface','ipv4','set','address',("name="+$p.Index),'source=static',("address="+$first.IPAddress+"/"+$first.PrefixLength),'gateway=none')
            } else {
                Get-NetIPAddress -InterfaceIndex $p.Index -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.PrefixOrigin -eq 'Manual' } | Remove-NetIPAddress -Confirm:$false
                Set-NetIPInterface -InterfaceIndex $p.Index -AddressFamily IPv4 -Dhcp Disabled
            }
            $start = 0
            if ($backup.Dhcp -ne 'Enabled' -and $addresses.Count -gt 0) { $start = 1 }
            for ($i=$start; $i -lt $addresses.Count; $i++) {
                if (-not (Get-NetIPAddress -InterfaceIndex $p.Index -IPAddress $addresses[$i].IPAddress -ErrorAction SilentlyContinue)) {
                    Run-Netsh @('interface','ipv4','add','address',("name="+$p.Index),("address="+$addresses[$i].IPAddress+"/"+$addresses[$i].PrefixLength))
                }
            }
            foreach ($route in $routes) {
                if (-not (Get-NetRoute -InterfaceIndex $p.Index -DestinationPrefix '0.0.0.0/0' -NextHop $route.NextHop -ErrorAction SilentlyContinue)) {
                    New-NetRoute -InterfaceIndex $p.Index -DestinationPrefix '0.0.0.0/0' -NextHop $route.NextHop -RouteMetric $route.RouteMetric | Out-Null
                }
            }
            if ($staticDns) { Set-DnsClientServerAddress -InterfaceIndex $p.Index -ServerAddresses $dns }
            else { Set-DnsClientServerAddress -InterfaceIndex $p.Index -ResetServerAddresses }
        }
        try {
            if ($p.Dhcp) {
                Run-Netsh @('interface','ipv4','set','address',("name="+$p.Index),'source=dhcp')
                Set-DnsClientServerAddress -InterfaceIndex $p.Index -ResetServerAddresses
            } else {
                $gateway = if ([string]::IsNullOrWhiteSpace($p.Gateway)) { 'none' } else { $p.Gateway }
                Run-Netsh @('interface','ipv4','set','address',("name="+$p.Index),'source=static',("address="+$p.Address),("mask="+$p.Mask),("gateway="+$gateway))
                $newDns = @($p.Dns1,$p.Dns2 | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
                if ($newDns.Count -gt 0) { Set-DnsClientServerAddress -InterfaceIndex $p.Index -ServerAddresses $newDns }
                else { Set-DnsClientServerAddress -InterfaceIndex $p.Index -ResetServerAddresses }
                $ready = $false
                for ($i=0; $i -lt 40; $i++) {
                    Start-Sleep -Milliseconds 200
                    $entry = Get-NetIPAddress -InterfaceIndex $p.Index -IPAddress $p.Address -ErrorAction SilentlyContinue
                    if ($entry.AddressState -eq 'Duplicate') { throw '입력한 IP가 다른 장비와 중복됩니다.' }
                    if ($entry.AddressState -eq 'Preferred') { $ready=$true; break }
                }
                if (-not $ready) { throw '설정한 IP가 사용 가능한 상태가 되지 않았습니다.' }
            }
            $verify = Get-NetIPInterface -InterfaceIndex $p.Index -AddressFamily IPv4
            if ($p.Dhcp -and $verify.Dhcp -ne 'Enabled') { throw 'DHCP 활성화 확인에 실패했습니다.' }
            if (-not $p.Dhcp -and $verify.Dhcp -ne 'Disabled') { throw '고정 IP 모드 확인에 실패했습니다.' }
            $actualDns = @((Get-DnsClientServerAddress -InterfaceIndex $p.Index -AddressFamily IPv4).ServerAddresses)
            if (-not $p.Dhcp -and $newDns.Count -gt 0 -and (Compare-Object $newDns $actualDns)) { throw 'DNS 적용 확인에 실패했습니다.' }
            if (-not $p.Dhcp -and $gateway -ne 'none' -and -not (Get-NetRoute -InterfaceIndex $p.Index -DestinationPrefix '0.0.0.0/0' -NextHop $gateway -ErrorAction SilentlyContinue)) { throw '게이트웨이 적용 확인에 실패했습니다.' }
            Write-Output ('설정 적용 완료. 백업: ' + $backupPath)
        } catch {
            $reason = $_.Exception.Message
            try { Restore-Original; Write-Output ('적용 실패: ' + $reason + "`n이전 설정 복원을 실행했습니다. 백업: " + $backupPath) }
            catch { Write-Output ('적용 실패: ' + $reason + "`n이전 설정 복원도 실패했습니다: " + $_.Exception.Message + "`n백업: " + $backupPath) }
            exit 1
        }
        """;
}
