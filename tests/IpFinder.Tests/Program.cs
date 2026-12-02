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
await Check("Existing subnet: no temporary address; no-response and local IP omitted", async () =>
{
    var fake = new FakeNetwork(selected);
    fake.Found = "192.168.10.1";
    var output = new List<DeviceResult>();
    var summary = await new ScanCoordinator(fake).ScanAsync(selected, Ipv4Subnet.Parse("192.168.10.0/24"), true, false, new Inline<DeviceResult>(d => { lock(output) output.Add(d); }), null, default);
    Assert(fake.AddCalls == 0 && fake.Lease.Disposals == 0 && summary.Found == 1 && output.Count == 1);
    Assert(!fake.Probed.Contains("192.168.10.20"));
    Assert(fake.Sources.All(s => s == "192.168.10.20"));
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
    public System.Collections.Concurrent.ConcurrentBag<string> Probed = new(), Sources = new();
    public Task<AdapterInfo> RefreshAsync(string id, CancellationToken token) => Task.FromResult(adapter);
    public Task<ITemporaryAddress> AddTemporaryAsync(AdapterInfo info, Ipv4Subnet subnet, IProgress<ScanProgress>? progress, CancellationToken token)
    { AddCalls++; AfterAdd?.Invoke(); return Task.FromResult<ITemporaryAddress>(Lease); }
    public Task<DeviceResult?> ProbeAsync(string source, string target, bool resolve, CancellationToken token)
    {
        Probed.Add(target); Sources.Add(source); OnProbe?.Invoke(); token.ThrowIfCancellationRequested();
        if (FailProbe) throw new InvalidOperationException("probe failed");
        return Task.FromResult<DeviceResult?>(target == Found ? new(target,"test","00-11-22-33-44-55",1,"ICMP 응답") : null);
    }
}
