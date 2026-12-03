using System.Net;
using System.Net.Sockets;

namespace IpFinder.Core;

public sealed record Ipv4Subnet(uint Network, int Prefix)
{
    public uint Mask => uint.MaxValue << (32 - Prefix);
    public uint Broadcast => Network | ~Mask;
    public int HostCount => checked((int)(Broadcast - Network - 1));
    public string Netmask => Format(Mask);
    public bool Contains(string address) => (ToUInt(address) & Mask) == Network;
    public bool IsHost(string address) => Contains(address) && ToUInt(address) > Network && ToUInt(address) < Broadcast;
    public override string ToString() => $"{Format(Network)}/{Prefix}";
    public IEnumerable<string> Hosts()
    {
        for (uint address = Network + 1; address < Broadcast; address++) yield return Format(address);
    }

    public IEnumerable<string> HostsFromBothEnds()
    {
        uint low = Network + 1, high = Broadcast - 1;
        while (low <= high)
        {
            yield return Format(low++);
            if (low <= high) yield return Format(high--);
        }
    }

    public static Ipv4Subnet Parse(string text)
    {
        var parts = text.Trim().Split('/');
        if (parts.Length != 2 || !int.TryParse(parts[1], out int prefix) || prefix < 20 || prefix > 30)
            throw new ArgumentException("검색 대역은 192.168.0.0/24 형식으로 입력하세요. /20 ~ /30 (최대 4,094개)를 지원합니다.");
        uint address = ToUInt(parts[0]);
        uint mask = uint.MaxValue << (32 - prefix);
        uint network = address & mask;
        ValidateUnicast(network);
        ValidateUnicast(network | ~mask);
        return new(network, prefix);
    }

    public static uint ToUInt(string text)
    {
        // IPAddress.TryParse accepts abbreviated and hex forms; the UI only accepts four decimal octets.
        var parts = text.Trim().Split('.');
        if (parts.Length != 4 || parts.Any(p => p.Length == 0 || p.Length > 3 || (p.Length > 1 && p[0] == '0') || p.Any(c => c < '0' || c > '9') || !byte.TryParse(p, out _)))
            throw new ArgumentException($"올바른 IPv4 주소가 아닙니다: {text}");
        uint result = 0;
        foreach (var part in parts) result = (result << 8) | byte.Parse(part);
        return result;
    }

    public static string Format(uint value) => $"{value >> 24}.{(value >> 16) & 255}.{(value >> 8) & 255}.{value & 255}";
    public static void ValidateUnicast(uint address)
    {
        uint first = address >> 24;
        if (first == 0 || first == 127 || first >= 224)
            throw new ArgumentException("루프백·멀티캐스트·예약 주소는 사용할 수 없습니다.");
    }

    public static int PrefixFromMask(string mask)
    {
        uint bits = ToUInt(mask);
        int prefix = 0;
        bool zeroSeen = false;
        for (int i = 31; i >= 0; i--)
        {
            bool set = (bits & (1u << i)) != 0;
            if (set && zeroSeen) throw new ArgumentException("서브넷 마스크의 비트가 연속적이지 않습니다.");
            if (set) prefix++; else zeroSeen = true;
        }
        if (prefix < 1 || prefix > 30) throw new ArgumentException("서브넷 마스크는 /1 ~ /30 범위여야 합니다.");
        return prefix;
    }
}

public sealed record AdapterAddress(string Address, int Prefix, bool Preferred = true, string Origin = "Manual")
{
    public bool CanDelete => Origin == "Manual";
    public string Display => $"{Address}/{Prefix} · {(Origin == "Dhcp" ? "DHCP" : CanDelete ? "수동" : "자동")}";
    public string Mask => Prefix == 0 ? "0.0.0.0" : Ipv4Subnet.Format(uint.MaxValue << (32 - Prefix));
    public bool Covers(Ipv4Subnet subnet) => Preferred && Prefix is >= 1 and <= 30 && Prefix <= subnet.Prefix &&
        (Ipv4Subnet.ToUInt(Address) & (uint.MaxValue << (32 - Prefix))) == (subnet.Network & (uint.MaxValue << (32 - Prefix)));
}

public sealed record AdapterInfo(string Id, int Index, string Name, string Description, bool IsUp,
    bool Dhcp, IReadOnlyList<AdapterAddress> Addresses, string Gateway, IReadOnlyList<string> Dns, string Mac)
{
    public string Display => $"{Name}  ·  {(IsUp ? "연결됨" : "연결 안 됨")}";
    public string AddressSummary => Addresses.Count == 0 ? "IPv4 주소 없음" : string.Join("   ·   ", Addresses.Select(a => $"{a.Address}/{a.Prefix}"));
}

public sealed record DeviceResult(string Address, string HostName, string Mac, long? Latency, string Method, bool IsLocal = false)
{
    public string DeviceType => IsLocal ? "내 PC" : "장비";
    public uint SortAddress => Ipv4Subnet.ToUInt(Address);
    public string LatencyText => Latency is null ? "—" : Latency == 0 ? "<1 ms" : $"{Latency} ms";
}

public sealed record ScanProgress(int Completed, int Total, string Message);
public sealed record ScanOptions(int MaxConcurrency = 32, int TimeoutMs = 700, bool IncludeArp = true)
{
    public void Validate()
    {
        if (MaxConcurrency is < 1 or > 128) throw new ArgumentException("동시 검색 수는 1 ~ 128이어야 합니다.");
        if (TimeoutMs is < 100 or > 3000) throw new ArgumentException("ICMP 대기 시간은 100 ~ 3,000ms여야 합니다.");
    }
}
public sealed record ScanSummary(int Completed, int Found, bool Cancelled, string? TemporaryAddress, int LocalFound = 0);
public sealed record NetworkProfile(string Name, bool Dhcp, string Address, string Mask, string Gateway, string Dns1, string Dns2, bool AddIp = false);

public static class ProfileValidation
{
    public static void Validate(NetworkProfile profile)
    {
        if (profile.AddIp) profile = profile with { Dhcp = false, Gateway = "", Dns1 = "", Dns2 = "" };
        if (profile.Dhcp) return;
        uint address = Ipv4Subnet.ToUInt(profile.Address);
        Ipv4Subnet.ValidateUnicast(address);
        int prefix = Ipv4Subnet.PrefixFromMask(profile.Mask);
        var subnet = new Ipv4Subnet(address & (uint.MaxValue << (32 - prefix)), prefix);
        if (!subnet.IsHost(profile.Address)) throw new ArgumentException("IP 주소에 네트워크 주소나 브로드캐스트 주소를 사용할 수 없습니다.");
        if (!string.IsNullOrWhiteSpace(profile.Gateway))
        {
            if (!subnet.IsHost(profile.Gateway) || Ipv4Subnet.ToUInt(profile.Gateway) == address)
                throw new ArgumentException("게이트웨이는 내 IP와 다른 동일 대역의 호스트 주소여야 합니다.");
        }
        foreach (var dns in new[] { profile.Dns1, profile.Dns2 }.Where(d => !string.IsNullOrWhiteSpace(d)))
            Ipv4Subnet.ValidateUnicast(Ipv4Subnet.ToUInt(dns));
        if (string.IsNullOrWhiteSpace(profile.Dns1) && !string.IsNullOrWhiteSpace(profile.Dns2))
            throw new ArgumentException("보조 DNS를 사용하려면 기본 DNS를 먼저 입력하세요.");
    }
}

public static class LocalAddressDeletion
{
    public static void Validate(AdapterInfo adapter, AdapterAddress selected)
    {
        Ipv4Subnet.ValidateUnicast(Ipv4Subnet.ToUInt(selected.Address));
        if (selected.Prefix is < 0 or > 32) throw new ArgumentException("IP의 접두사 길이가 올바르지 않습니다.");
        if (!selected.CanDelete) throw new InvalidOperationException("DHCP 또는 자동 할당 주소는 직접 삭제할 수 없습니다. DHCP 설정을 사용하세요.");
        if (!adapter.Addresses.Any(a => a.Address == selected.Address && a.Prefix == selected.Prefix && a.CanDelete))
            throw new InvalidOperationException("선택한 어댑터에 해당 수동 IP가 없습니다. 새로 고침 후 다시 선택하세요.");
    }
}
