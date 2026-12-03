namespace IpFinder.Core;

public interface ITemporaryAddress : IAsyncDisposable
{
    string Address { get; }
}

public interface IScanNetwork
{
    Task<AdapterInfo> RefreshAsync(string adapterId, CancellationToken cancellationToken);
    Task<ITemporaryAddress> AddTemporaryAsync(AdapterInfo adapter, Ipv4Subnet subnet, IProgress<ScanProgress>? progress, CancellationToken cancellationToken);
    Task<DeviceResult?> ProbeAsync(string source, string destination, bool resolveNames, ScanOptions options, CancellationToken cancellationToken);
}

public sealed class ScanCoordinator(IScanNetwork network)
{
    public async Task<ScanSummary> ScanAsync(AdapterInfo selected, Ipv4Subnet subnet, bool autoAdd, bool resolveNames,
        IProgress<DeviceResult>? results, IProgress<ScanProgress>? progress, CancellationToken cancellationToken, ScanOptions? options = null)
    {
        options ??= new ScanOptions();
        options.Validate();
        var adapter = await network.RefreshAsync(selected.Id, cancellationToken);
        if (!adapter.IsUp) throw new InvalidOperationException("선택한 어댑터가 연결되어 있지 않습니다. 케이블 또는 Wi-Fi 연결을 확인하세요.");
        // Prefer an address inside the requested range, then the most specific local prefix.
        // A broader address listed first may use a source outside a device's return subnet.
        string? source = adapter.Addresses.Where(a => a.Covers(subnet))
            .OrderByDescending(a => subnet.IsHost(a.Address)).ThenByDescending(a => a.Prefix)
            .FirstOrDefault()?.Address;
        ITemporaryAddress? temporary = null;
        int completed = 0, found = 0, localFound = 0;
        bool cancelled = false;
        try
        {
            if (source is null)
            {
                if (!autoAdd) throw new InvalidOperationException("이 어댑터에 검색 대역의 IP가 없습니다. ‘없는 대역은 임시 IP 자동 추가’를 켜세요.");
                progress?.Report(new(0, subnet.HostCount, "검색용 임시 IP를 준비하고 있습니다…"));
                temporary = await network.AddTemporaryAsync(adapter, subnet, progress, cancellationToken);
                source = temporary.Address;
            }
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new(0, subnet.HostCount, $"{source}에서 양끝 병렬 검색 · 동시 {options.MaxConcurrency}개 · ICMP {options.TimeoutMs}ms"));
            var localAddresses = adapter.Addresses.GroupBy(a => a.Address).ToDictionary(g => g.Key, g => g.First());
            await Parallel.ForEachAsync(subnet.HostsFromBothEnds(), new ParallelOptions { MaxDegreeOfParallelism = options.MaxConcurrency, CancellationToken = cancellationToken }, async (ip, token) =>
            {
                if (ip != temporary?.Address)
                {
                    // Registered local IPs are known from the adapter, not inferred from a remote ping.
                    var device = localAddresses.TryGetValue(ip, out var local)
                        ? new DeviceResult(ip, Environment.MachineName, adapter.Mac, null, local.Preferred ? "로컬 등록" : "로컬 등록 · 상태 확인", true)
                        : await network.ProbeAsync(source, ip, resolveNames, options, token);
                    if (device is not null)
                    {
                        Interlocked.Increment(ref found);
                        if (device.IsLocal) Interlocked.Increment(ref localFound);
                        results?.Report(device);
                    }
                }
                int done = Interlocked.Increment(ref completed);
                progress?.Report(new(done, subnet.HostCount, $"{done:N0} / {subnet.HostCount:N0} 확인 · 결과 {Volatile.Read(ref found)}개 · 내 PC {Volatile.Read(ref localFound)}개"));
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { cancelled = true; }
        finally
        {
            if (temporary is not null)
            {
                progress?.Report(new(completed, subnet.HostCount, "검색용 임시 IP를 삭제하고 있습니다…"));
                // Cleanup never inherits the cancelled search token. An error must surface to the UI.
                await temporary.DisposeAsync();
            }
        }
        return new(completed, found, cancelled, temporary?.Address, localFound);
    }
}
