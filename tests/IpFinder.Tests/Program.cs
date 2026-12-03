using IpFinder.Core;

int passed = 0;
async Task Check(string name, Func<Task> test)
{
    await test(); passed++; Console.WriteLine($"PASS {name}");
}
void Assert(bool condition, string reason = "Assertion failed") { if (!condition) throw new Exception(reason); }
async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); } catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

await Check("CIDR normalization and host boundaries", () =>
{
    var subnet = Ipv4Subnet.Parse("192.168.10.99/24");
    Assert(subnet.ToString() == "192.168.10.0/24" && subnet.HostCount == 254 && subnet.Netmask == "255.255.255.0");
    Assert(subnet.Hosts().First() == "192.168.10.1" && subnet.Hosts().Last() == "192.168.10.254");
    Assert(!subnet.IsHost("192.168.10.0") && !subnet.IsHost("192.168.10.255") && !subnet.Contains("192.168.11.1"));
    return Task.CompletedTask;
});
await Check("Widget defaults to bottom right without covering the taskbar", () =>
{
    Assert(WidgetPlacement.Fit(null, null, 312, 190, 0, 0, 1920, 1040) == (1588, 830)); return Task.CompletedTask;
});
await Check("Widget restores offscreen coordinates inside the current monitor", () =>
{
    Assert(WidgetPlacement.Fit(6000, -500, 312, 190, 0, 0, 1920, 1040) == (1608, 0)); return Task.CompletedTask;
});
await Check("Widget supports negative multi-monitor coordinates", () =>
{
    Assert(WidgetPlacement.Fit(-1800, 100, 312, 190, -1920, 0, 0, 1040) == (-1800, 100)); return Task.CompletedTask;
});
await Check("Widget can fit a work area smaller than its size", () =>
{
    Assert(WidgetPlacement.Fit(999, 999, 312, 190, 0, 0, 200, 100) == (0, 0)); return Task.CompletedTask;
});
await Check("Widget preferences preserve position, pin and adapter selection", () =>
{
    var p = new WidgetPreferences(-100, 300, false, "test-adapter");
    Assert(System.Text.Json.JsonSerializer.Deserialize<WidgetPreferences>(System.Text.Json.JsonSerializer.Serialize(p)) == p);
    Assert(System.Text.Json.JsonSerializer.Deserialize<WidgetPreferences>("{}")!.KeepOnTop); return Task.CompletedTask;
});
foreach (int prefix in new[] { 20, 24, 29, 30 })
    await Check($"Both-end order covers /{prefix} exactly once", () =>
    {
        var subnet = Ipv4Subnet.Parse($"192.168.0.0/{prefix}");
        var ordered = subnet.HostsFromBothEnds().ToArray();
        Assert(ordered.Length == subnet.HostCount && ordered.Distinct().Count() == subnet.HostCount);
        Assert(ordered.OrderBy(Ipv4Subnet.ToUInt).SequenceEqual(subnet.Hosts()));
        Assert(ordered[0] == Ipv4Subnet.Format(subnet.Network + 1) && ordered[1] == Ipv4Subnet.Format(subnet.Broadcast - 1));
        return Task.CompletedTask;
    });
foreach (var invalid in new[] { "192.168.1.0/19", "192.168.1.0/31", "192.168.1.0", "127.0.0.0/24", "224.0.0.0/24", "0.0.0.0/24", "0xc0.168.1.0/24", "192.168.999.0/24", "192.168.1/24", "010.168.1.0/24" })
    await Check($"Reject invalid range {invalid}", () => Throws<ArgumentException>(() => Task.FromResult(Ipv4Subnet.Parse(invalid))));
await Check("Scan size is bounded", () => { Assert(Ipv4Subnet.Parse("10.0.0.0/20").HostCount == 4094); Assert(Ipv4Subnet.Parse("10.0.0.0/30").HostCount == 2); return Task.CompletedTask; });
await Check("Non-contiguous mask rejected", () => Throws<ArgumentException>(() => Task.FromResult(Ipv4Subnet.PrefixFromMask("255.0.255.0"))));
await Check("Static profile validates gateway and DNS", () =>
{
    ProfileValidation.Validate(new("test", false, "192.168.1.20", "255.255.255.0", "192.168.1.1", "1.1.1.1", ""));
    return Task.CompletedTask;
});
await Check("Off-subnet gateway rejected", () => Throws<ArgumentException>(() => { ProfileValidation.Validate(new("", false, "192.168.1.20", "255.255.255.0", "192.168.2.1", "", "")); return Task.CompletedTask; }));
await Check("Broadcast static address rejected", () => Throws<ArgumentException>(() => { ProfileValidation.Validate(new("", false, "192.168.1.255", "255.255.255.0", "", "", "")); return Task.CompletedTask; }));
await Check("Secondary DNS without primary rejected", () => Throws<ArgumentException>(() => { ProfileValidation.Validate(new("", false, "192.168.1.20", "255.255.255.0", "", "", "1.1.1.1")); return Task.CompletedTask; }));
await Check("IP addition only validates IP and mask", () =>
{
    ProfileValidation.Validate(new("add", false, "192.168.2.20", "255.255.255.0", "invalid", "invalid", "invalid", true));
    return Task.CompletedTask;
});
await Check("IP addition cannot bypass validation through DHCP flag", () => Throws<ArgumentException>(() =>
{
    ProfileValidation.Validate(new("add", true, "invalid", "255.255.255.0", "", "", "", true)); return Task.CompletedTask;
}));
await Check("Legacy profiles default to replacement, addition mode survives serialization", () =>
{
    var legacy = System.Text.Json.JsonSerializer.Deserialize<NetworkProfile>("{\"Name\":\"old\",\"Dhcp\":true}");
    Assert(legacy is not null && !legacy.AddIp);
    var profile = new NetworkProfile("add", false, "192.168.2.20", "255.255.255.0", "", "", "", true);
    Assert(System.Text.Json.JsonSerializer.Deserialize<NetworkProfile>(System.Text.Json.JsonSerializer.Serialize(profile)) == profile);
    return Task.CompletedTask;
});

var selected = new AdapterInfo("test", 4, "Ethernet", "Test", true, true, new[] { new AdapterAddress("192.168.10.20", 24) }, "192.168.10.1", new[] { "192.168.10.1" }, "00-11-22-33-44-55");
var range = Ipv4Subnet.Parse("192.168.0.0/29");
await Check("Coordinator uses both ends without duplicate probes", async () =>
{
    var adapter = selected with { Addresses = new[] { new AdapterAddress("192.168.0.20", 24) } };
    var fake = new FakeNetwork(adapter);
    var settings = new ScanOptions(1, 350, false);
    await new ScanCoordinator(fake).ScanAsync(adapter, range, false, false, null, null, default, settings);
    Assert(fake.ProbeOrder.SequenceEqual(new[] { "192.168.0.1", "192.168.0.6", "192.168.0.2", "192.168.0.5", "192.168.0.3", "192.168.0.4" }));
    Assert(fake.ReceivedOptions.Count == 6 && fake.ReceivedOptions.All(o => o == settings));
});
await Check("Requested concurrency is respected and probes overlap", async () =>
{
    var adapter = selected with { Addresses = new[] { new AdapterAddress("192.168.0.20", 24) } };
    var fake = new FakeNetwork(adapter) { DelayMs = 20 };
    await new ScanCoordinator(fake).ScanAsync(adapter, Ipv4Subnet.Parse("192.168.0.0/27"), false, false, null, null, default, new ScanOptions(4));
    Assert(fake.MaxActive is >= 2 and <= 4);
    Assert(fake.Probed.Count == 29 && fake.Probed.Distinct().Count() == 29);
});
foreach (var invalid in new[] { new ScanOptions(0), new ScanOptions(129), new ScanOptions(32, 99), new ScanOptions(32, 3001) })
    await Check($"Invalid search options rejected before IP addition: {invalid}", async () =>
    {
        var fake = new FakeNetwork(selected);
        await Throws<ArgumentException>(() => new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, default, invalid));
        Assert(fake.AddCalls == 0 && fake.Probed.Count == 0);
    });
await Check("Existing subnet: local PC is included and nonresponding remote IPs are omitted", async () =>
{
    var fake = new FakeNetwork(selected);
    fake.Found = "192.168.10.1";
    var output = new List<DeviceResult>();
    var summary = await new ScanCoordinator(fake).ScanAsync(selected, Ipv4Subnet.Parse("192.168.10.0/24"), true, false, new Inline<DeviceResult>(d => { lock(output) output.Add(d); }), null, default);
    Assert(fake.AddCalls == 0 && fake.Lease.Disposals == 0 && summary.Found == 2 && summary.LocalFound == 1 && output.Count == 2);
    Assert(output.Single(d => d.IsLocal).Address == "192.168.10.20" && output.Single(d => d.IsLocal).Method == "로컬 등록" && output.Single(d => d.IsLocal).Latency is null);
    Assert(!fake.Probed.Contains("192.168.10.20"));
    Assert(fake.Sources.All(s => s == "192.168.10.20"));
});
await Check("Every permanent local IP in the search range is shown once", async () =>
{
    var adapter = selected with { Addresses = new[] { new AdapterAddress("192.168.0.2", 29), new AdapterAddress("192.168.0.3", 29), new AdapterAddress("192.168.10.20", 24) } };
    var fake = new FakeNetwork(adapter); var output = new List<DeviceResult>();
    var summary = await new ScanCoordinator(fake).ScanAsync(adapter, range, true, false, new Inline<DeviceResult>(d => { lock(output) output.Add(d); }), null, default);
    Assert(summary.Found == 2 && summary.LocalFound == 2 && output.All(d => d.IsLocal));
    Assert(output.Select(d => d.Address).Order().SequenceEqual(new[] { "192.168.0.2", "192.168.0.3" }));
    Assert(!fake.Probed.Contains("192.168.0.2") && !fake.Probed.Contains("192.168.0.3"));
});
await Check("A registered local IP needing attention is labeled without a fabricated response", async () =>
{
    var adapter = selected with { Addresses = new[] { new AdapterAddress("192.168.0.2",29,false) } };
    var fake = new FakeNetwork(adapter); var output = new List<DeviceResult>();
    await new ScanCoordinator(fake).ScanAsync(adapter, range, true, false, new Inline<DeviceResult>(d => { lock(output) output.Add(d); }), null, default);
    Assert(output.Single().IsLocal && output.Single().Method.Contains("상태 확인") && output.Single().Latency is null);
    Assert(!fake.Probed.Contains("192.168.0.2") && !fake.Probed.Contains(fake.Lease.Address));
});
await Check("Manual local IP can be selected for deletion", () =>
{
    LocalAddressDeletion.Validate(selected, selected.Addresses[0]); return Task.CompletedTask;
});
await Check("Remote IP cannot be deleted using local selection", () => Throws<InvalidOperationException>(() =>
{
    LocalAddressDeletion.Validate(selected, new("192.168.10.99",24)); return Task.CompletedTask;
}));
await Check("DHCP local IP cannot be directly deleted", () => Throws<InvalidOperationException>(() =>
{
    var address = new AdapterAddress("192.168.10.20",24,true,"Dhcp");
    LocalAddressDeletion.Validate(selected with { Addresses = new[] { address } }, address); return Task.CompletedTask;
}));
await Check("Deletion rejects a stale prefix selection", () => Throws<InvalidOperationException>(() =>
{
    LocalAddressDeletion.Validate(selected, new("192.168.10.20",25)); return Task.CompletedTask;
}));
await Check("Manual /32 address can be selected for deletion", () =>
{
    var address = new AdapterAddress("192.168.10.20",32);
    LocalAddressDeletion.Validate(selected with { Addresses = new[] { address } }, address); return Task.CompletedTask;
});
await Check("Missing subnet: add then delete; temporary source is excluded", async () =>
{
    var fake = new FakeNetwork(selected) { Found = "192.168.0.1" };
    var summary = await new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, default);
    Assert(fake.AddCalls == 1 && fake.Lease.Disposals == 1 && summary.Found == 1 && summary.TemporaryAddress == "192.168.0.6");
    Assert(!fake.Probed.Contains(fake.Lease.Address) && fake.Sources.All(s => s == fake.Lease.Address));
});
await Check("Cancel after temporary add still deletes address", async () =>
{
    using var cts = new CancellationTokenSource();
    var fake = new FakeNetwork(selected) { AfterAdd = () => cts.Cancel() };
    var summary = await new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, cts.Token);
    Assert(summary.Cancelled && fake.Lease.Disposals == 1 && fake.Probed.Count == 0);
});
await Check("Cancel during probes waits for cleanup", async () =>
{
    using var cts = new CancellationTokenSource();
    var fake = new FakeNetwork(selected) { OnProbe = () => cts.Cancel() };
    var summary = await new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, cts.Token);
    Assert(summary.Cancelled && fake.Lease.Disposals == 1);
});
await Check("Probe failure still deletes address", async () =>
{
    var fake = new FakeNetwork(selected) { FailProbe = true };
    await Throws<InvalidOperationException>(() => new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, default));
    Assert(fake.Lease.Disposals == 1);
});
await Check("Cleanup failure is surfaced rather than reported as success", async () =>
{
    var fake = new FakeNetwork(selected); fake.Lease.FailCleanup = true;
    await Throws<IOException>(() => new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, default));
    Assert(fake.Lease.Disposals == 1);
});
await Check("Disabled automatic add blocks off-subnet scan", async () =>
{
    var fake = new FakeNetwork(selected);
    await Throws<InvalidOperationException>(() => new ScanCoordinator(fake).ScanAsync(selected, range, false, false, null, null, default));
    Assert(fake.AddCalls == 0 && fake.Probed.Count == 0);
});
await Check("Disconnected refreshed adapter blocks scan", async () =>
{
    var fake = new FakeNetwork(selected with { IsUp = false });
    await Throws<InvalidOperationException>(() => new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, default));
    Assert(fake.AddCalls == 0);
});
await Check("Tentative address is not used as source", async () =>
{
    var fake = new FakeNetwork(selected with { Addresses = new[] { new AdapterAddress("192.168.0.2", 29, false) } });
    await new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, default);
    Assert(fake.AddCalls == 1);
});
await Check("Broader local subnet covers narrower scan range", async () =>
{
    var fake = new FakeNetwork(selected with { Addresses = new[] { new AdapterAddress("192.168.0.20", 24) } });
    await new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, default);
    Assert(fake.AddCalls == 0);
});
await Check("Narrow local subnet cannot cover a wider search", async () =>
{
    var fake = new FakeNetwork(selected with { Addresses = new[] { new AdapterAddress("192.168.0.2", 30) } });
    await new ScanCoordinator(fake).ScanAsync(selected, range, true, false, null, null, default);
    Assert(fake.AddCalls == 1);
});

await Check("Multihomed adapter prefers the matching subnet over an earlier broad address", async () =>
{
    var adapter = selected with { Addresses = new[] { new AdapterAddress("192.168.2.10",16), new AdapterAddress("192.168.3.16",24) } };
    var fake = new FakeNetwork(adapter);
    await new ScanCoordinator(fake).ScanAsync(adapter, Ipv4Subnet.Parse("192.168.3.0/24"), false, false, null, null, default);
    Assert(fake.AddCalls == 0 && fake.Sources.All(s => s == "192.168.3.16"));
});
await Check("An in-range source is preferred even when an out-of-range source has a longer prefix", async () =>
{
    var adapter = selected with { Addresses = new[] { new AdapterAddress("192.168.3.200",24), new AdapterAddress("192.168.3.16",16) } };
    var fake = new FakeNetwork(adapter);
    await new ScanCoordinator(fake).ScanAsync(adapter, Ipv4Subnet.Parse("192.168.3.0/25"), false, false, null, null, default);
    Assert(fake.Sources.All(s => s == "192.168.3.16"));
});
await Check("Matching tentative sources are never preferred over a usable broader address", async () =>
{
    var adapter = selected with { Addresses = new[] { new AdapterAddress("192.168.3.16",24,false), new AdapterAddress("192.168.2.10",16) } };
    var fake = new FakeNetwork(adapter);
    await new ScanCoordinator(fake).ScanAsync(adapter, Ipv4Subnet.Parse("192.168.3.0/24"), false, false, null, null, default);
    Assert(fake.AddCalls == 0 && fake.Sources.All(s => s == "192.168.2.10"));
});
Console.WriteLine($"\n{passed} checks passed. No real adapter settings were modified.");

sealed class Inline<T>(Action<T> report) : IProgress<T> { public void Report(T value) => report(value); }
sealed class FakeLease : ITemporaryAddress
{
    public string Address => "192.168.0.6";
    public int Disposals;
    public bool FailCleanup;
    public ValueTask DisposeAsync() { Interlocked.Increment(ref Disposals); if (FailCleanup) throw new IOException("cleanup failed"); return ValueTask.CompletedTask; }
}
sealed class FakeNetwork(AdapterInfo adapter) : IScanNetwork
{
    public FakeLease Lease = new();
    public int AddCalls;
    public string? Found;
    public bool FailProbe;
    public Action? AfterAdd, OnProbe;
    public int DelayMs, Active, MaxActive;
    public System.Collections.Concurrent.ConcurrentQueue<string> ProbeOrder = new();
    public System.Collections.Concurrent.ConcurrentBag<ScanOptions> ReceivedOptions = new();
    public System.Collections.Concurrent.ConcurrentBag<string> Probed = new(), Sources = new();
    public Task<AdapterInfo> RefreshAsync(string id, CancellationToken token) => Task.FromResult(adapter);
    public Task<ITemporaryAddress> AddTemporaryAsync(AdapterInfo info, Ipv4Subnet subnet, IProgress<ScanProgress>? progress, CancellationToken token)
    { AddCalls++; AfterAdd?.Invoke(); return Task.FromResult<ITemporaryAddress>(Lease); }
    public async Task<DeviceResult?> ProbeAsync(string source, string target, bool resolve, ScanOptions options, CancellationToken token)
    {
        ProbeOrder.Enqueue(target); ReceivedOptions.Add(options);
        Probed.Add(target); Sources.Add(source); OnProbe?.Invoke(); token.ThrowIfCancellationRequested();
        if (FailProbe) throw new InvalidOperationException("probe failed");
        int active = Interlocked.Increment(ref Active);
        int previous;
        do { previous = Volatile.Read(ref MaxActive); if (previous >= active) break; }
        while (Interlocked.CompareExchange(ref MaxActive, active, previous) != previous);
        try
        {
            if (DelayMs > 0) await Task.Delay(DelayMs, token);
            return target == Found ? new(target,"test","00-11-22-33-44-55",1,"ICMP 응답") : null;
        }
        finally { Interlocked.Decrement(ref Active); }
    }
}
