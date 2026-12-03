using System.ComponentModel;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Principal;
using IpFinder.Core;

namespace IpFinder.Services;

public sealed class WindowsNetwork : IScanNetwork
{
    private readonly List<TemporaryAddress> pending = new();
    private Dictionary<string, AdapterInfo> localAddresses = new();
    public bool HasPendingCleanup => pending.Count != 0;
    public static bool IsAdministrator => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public static List<AdapterInfo> GetAdapters() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.NetworkInterfaceType is not NetworkInterfaceType.Loopback and not NetworkInterfaceType.Tunnel && n.Supports(NetworkInterfaceComponent.IPv4))
        .Select(ReadAdapter).OrderByDescending(a => a.IsUp).ThenBy(a => a.Name).ToList();

    private static AdapterInfo ReadAdapter(NetworkInterface nic)
    {
        var p = nic.GetIPProperties();
        var v4 = p.GetIPv4Properties();
        var addresses = p.UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
            .Select(a => new AdapterAddress(a.Address.ToString(), a.PrefixLength, a.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred, a.PrefixOrigin.ToString())).ToList();
        return new(nic.Id, v4.Index, nic.Name, nic.Description, nic.OperationalStatus == OperationalStatus.Up,
            v4.IsDhcpEnabled, addresses,
            p.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "",
            p.DnsAddresses.Where(a => a.AddressFamily == AddressFamily.InterNetwork).Select(a => a.ToString()).ToArray(),
            string.Join("-", nic.GetPhysicalAddress().GetAddressBytes().Select(b => b.ToString("X2"))));
    }

    public Task<AdapterInfo> RefreshAsync(string adapterId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var adapters = GetAdapters();
        localAddresses = adapters.Where(a => a.IsUp).SelectMany(a => a.Addresses.Select(ip => (ip.Address, Adapter: a)))
            .GroupBy(item => item.Address).ToDictionary(g => g.Key, g => g.First().Adapter);
        var nic = adapters.FirstOrDefault(a => a.Id == adapterId)
            ?? throw new InvalidOperationException("어댑터가 제거되었습니다. 새로 고침 후 다시 선택하세요.");
        return Task.FromResult(nic);
    }

    public async Task<ITemporaryAddress> AddTemporaryAsync(AdapterInfo adapter, Ipv4Subnet subnet, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        if (!IsAdministrator) throw new InvalidOperationException("검색 대역을 자동 추가하려면 왼쪽 아래 ‘관리자 권한으로 실행’을 누르세요.");
        if (HasPendingCleanup) throw new InvalidOperationException("이전 검색의 임시 IP를 먼저 삭제해야 합니다. ‘임시 IP 정리’를 누르세요.");
        await SettingsService.EnsureDuplicateDetectionAsync(adapter.Index, cancellationToken);
        var allLocal = GetAdapters().SelectMany(a => a.Addresses).Select(a => a.Address).ToHashSet();
        // Use a temporary native address entry. Unlike New-NetIPAddress, this does not deliberately disable DHCP.
        // DAD and a post-add snapshot guard are mandatory: a successful API call alone does not prove uniqueness.
        int attempts = Math.Min(16, subnet.HostCount);
        for (int offset = 1; offset <= attempts; offset++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string candidate = Ipv4Subnet.Format(subnet.Broadcast - (uint)offset);
            if (allLocal.Contains(candidate)) continue;
            progress?.Report(new(0, subnet.HostCount, $"임시 IP {candidate}/{subnet.Prefix} · 중복 확인 중…"));
            uint result = NativeNetwork.AddIPAddress(NativeNetwork.NativeAddress(candidate), NativeNetwork.NativeAddress(subnet.Netmask), (uint)adapter.Index, out uint context, out _);
            if (result != 0) throw new Win32Exception((int)result, "검색용 임시 IP를 추가하지 못했습니다. 기존 IP를 교체하는 방식으로 전환하지 않습니다.");
            var lease = new TemporaryAddress(this, adapter.Id, candidate, context);
            pending.Add(lease);
            bool ready = false, duplicate = false;
            try
            {
                for (int wait = 0; wait < 40; wait++)
                {
                    await Task.Delay(200, cancellationToken);
                    var current = await RefreshAsync(adapter.Id, cancellationToken);
                    if (current.Dhcp != adapter.Dhcp || adapter.Addresses.Where(a => a.Preferred).Any(a => !current.Addresses.Any(b => a.Address == b.Address && a.Prefix == b.Prefix)) ||
                        current.Gateway != adapter.Gateway || !current.Dns.SequenceEqual(adapter.Dns))
                        throw new InvalidOperationException("기존 네트워크 설정의 변화가 감지되어 검색을 중단했습니다. 임시 IP를 제거합니다. 어댑터 설정을 확인하세요.");
                    var nic = NetworkInterface.GetAllNetworkInterfaces().First(n => n.Id == adapter.Id);
                    var entry = nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.ToString() == candidate);
                    if (entry?.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Duplicate) { duplicate = true; break; }
                    if (entry?.DuplicateAddressDetectionState == DuplicateAddressDetectionState.Preferred) { ready = true; break; }
                }
                if (ready) return lease;
            }
            catch
            {
                await lease.DisposeAsync();
                throw;
            }
            await lease.DisposeAsync();
            if (!duplicate) throw new InvalidOperationException("임시 IP가 사용 가능한 상태로 전환되지 않았습니다. 네트워크 연결과 Windows 정책을 확인하세요.");
        }
        throw new InvalidOperationException("임시 주소 후보에서 충돌이 발생했습니다. 검색 대역의 사용 가능한 주소를 확인하세요.");
    }

    public async Task<DeviceResult?> ProbeAsync(string source, string destination, bool resolveNames, ScanOptions options, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (localAddresses.TryGetValue(destination, out var local))
            return new(destination, Environment.MachineName, local.Mac, null, "로컬 등록", true);
        var result = await Task.Run(() =>
        {
            long? latency = NativeNetwork.Echo(source, destination, options.TimeoutMs);
            string? mac = options.IncludeArp ? NativeNetwork.Arp(source, destination) : null;
            return (latency, mac);
        }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (result.latency is null && result.mac is null) return null;
        string host = "—";
        if (resolveNames)
        {
            try { host = (await Dns.GetHostEntryAsync(destination).WaitAsync(TimeSpan.FromMilliseconds(800), cancellationToken)).HostName; }
            catch (SocketException) { }
            catch (TimeoutException) { }
        }
        return new(destination, host, result.mac ?? "—", result.latency, result.latency is not null ? "ICMP 응답" : "ARP 확인");
    }

    public async Task CleanupAsync()
    {
        var errors = new List<string>();
        foreach (var item in pending.ToArray())
        {
            try { await item.DisposeAsync(); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
    }

    private sealed class TemporaryAddress(WindowsNetwork owner, string adapterId, string address, uint context) : ITemporaryAddress
    {
        public string Address => address;
        private bool disposed;
        public ValueTask DisposeAsync()
        {
            if (disposed) return ValueTask.CompletedTask;
            uint result = NativeNetwork.DeleteIPAddress(context);
            if (result != 0)
            {
                var current = GetAdapters().FirstOrDefault(a => a.Id == adapterId);
                if (current?.Addresses.Any(a => a.Address == Address) == true)
                    throw new Win32Exception((int)result, $"임시 IP {Address} 삭제에 실패했습니다. ‘임시 IP 정리’로 다시 시도하세요.");
            }
            // Do not report successful cleanup until the address is actually absent.
            var remaining = GetAdapters().FirstOrDefault(a => a.Id == adapterId);
            if (remaining?.Addresses.Any(a => a.Address == Address) == true)
                throw new InvalidOperationException($"임시 IP {Address}가 아직 남아 있습니다. ‘임시 IP 정리’를 다시 누르세요.");
            disposed = true;
            owner.pending.Remove(this);
            return ValueTask.CompletedTask;
        }
    }
}
