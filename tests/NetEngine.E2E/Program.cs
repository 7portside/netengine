using System.Net;
using System.Net.Sockets;
using System.Text;
using NetEngine.Core.Interop;
using NetEngine.Core.Models;
using NetEngine.Core.Services;

// Manual end-to-end smoke test for the native shim. Needs the native runtime built first:
//   scripts\build-native.ps1
// Run:
//   dotnet run --project tests\NetEngine.E2E
//
// It launches Windows' built-in curl (x64 and x86) with shim.dll injected and verifies:
//   - loopback stays reachable when sockets are bound to an adapter,
//   - a public HTTPS request succeeds when bound to the active adapter,
//   - binding to a real but unrouted adapter fails (proves the socket is really pinned),
//   - block mode blocks public requests and still allows loopback.

var dataDir = Path.Combine(Path.GetTempPath(), "netengine-e2e-" + Guid.NewGuid().ToString("N"));
var paths = new AppPaths(dataDir);
var log = new LogService(paths);
var settings = new AppSettings { RequireInternetProbe = false, SkipLocalDestinations = true, VpnPatterns = new AppSettings().VpnPatterns };
using var network = new NetworkMonitorService(log, settings);
var injector = new ShimInjector(log);

Console.OutputEncoding = Encoding.UTF8;
Console.WriteLine($"Native root: {injector.NativeRoot} (available: {injector.IsAvailable})");
if (!injector.IsAvailable)
{
    Console.Error.WriteLine("Native runtime is missing. Run scripts\\build-native.ps1 first.");
    return 2;
}

await Task.Delay(300);
network.Refresh();
var adapters = network.Adapters;
Console.WriteLine("Adapters:");
foreach (var a in adapters)
{
    Console.WriteLine($"  [{a.Kind}{(a.IsVpn ? "/VPN" : "")}] {a.Name} | if={a.IfIndexV4}/{a.IfIndexV6} | active={a.IsActive} avail={a.IsAvailable} | ip4={a.PrimaryIPv4} gw={a.PrimaryGateway} | {a.StatusReason}");
}

var active = adapters.FirstOrDefault(a => a.Kind == AdapterKind.UsbTether && a.IsActive && a.PrimaryIfIndex > 0)
             ?? adapters.FirstOrDefault(a => a.IsActive && !a.IsVpn && a.PrimaryIfIndex > 0);
if (active is null)
{
    Console.Error.WriteLine("No active non-VPN adapter found for the smoke test.");
    return 3;
}

var unrouted = adapters.FirstOrDefault(a => !a.IsActive && a.PrimaryIfIndex > 0 && !a.IsVpn)
               ?? adapters.FirstOrDefault(a => !a.IsAvailable && a.PrimaryIfIndex > 0 && !a.IsVpn);

Console.WriteLine($"Using active adapter: {active.Name} (if={active.IfIndexV4}/{active.IfIndexV6})");
Console.WriteLine($"Unrouted adapter: {unrouted?.Name ?? "<none>"} (if={unrouted?.PrimaryIfIndex})");

using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
var loopPort = ((IPEndPoint)listener.LocalEndpoint).Port;
var serverCts = new CancellationTokenSource();
var serverTask = Task.Run(async () =>
{
    while (!serverCts.IsCancellationRequested)
    {
        try
        {
            using var client = await listener.AcceptTcpClientAsync(serverCts.Token);
            using var stream = client.GetStream();
            var buffer = new byte[2048];
            await stream.ReadAsync(buffer, serverCts.Token);
            var body = Encoding.ASCII.GetBytes("LOOPBACK-OK");
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header, serverCts.Token);
            await stream.WriteAsync(body, serverCts.Token);
        }
        catch (OperationCanceledException)
        {
            break;
        }
        catch
        {
            // Ignore a client that disconnected early.
        }
    }
});

var failures = 0;
var bindActive = new ResolvedRoute
{
    Mode = ShimMode.Bind,
    IfIndexV4 = active.IfIndexV4,
    IfIndexV6 = active.IfIndexV6,
    HasV4 = active.HasIPv4,
    HasV6 = active.HasIPv6,
    AdapterId = active.Id,
    AdapterName = active.Name,
};

try
{
    var loop = RunCurl(injector, "x64", $"http://127.0.0.1:{loopPort}/", bindActive);
    Check("x64 bind -> loopback", loop.ExitCode == 0 && loop.Output.Contains("LOOPBACK-OK"), loop.Describe());

    var pub = RunCurl(injector, "x64", "https://api.ipify.org", bindActive);
    Check("x64 bind -> public HTTPS", pub.ExitCode == 0 && pub.Output.Trim().Length >= 7, pub.Describe());

    if (unrouted is not null)
    {
        var badRoute = new ResolvedRoute
        {
            Mode = ShimMode.Bind,
            IfIndexV4 = unrouted.PrimaryIfIndex,
            IfIndexV6 = unrouted.PrimaryIfIndex,
            HasV4 = true,
            HasV6 = false,
            AdapterId = unrouted.Id,
            AdapterName = unrouted.Name,
        };
        var bad = RunCurl(injector, "x64", "https://api.ipify.org", badRoute);
        Check("x64 bind -> unrouted adapter fails", bad.ExitCode != 0, bad.Describe());

        var badLoop = RunCurl(injector, "x64", $"http://127.0.0.1:{loopPort}/", badRoute);
        Check("x64 bind(unrouted) -> loopback still works", badLoop.ExitCode == 0 && badLoop.Output.Contains("LOOPBACK-OK"), badLoop.Describe());
    }

    var block = new ResolvedRoute { Mode = ShimMode.Block };
    var blockPub = RunCurl(injector, "x64", "https://api.ipify.org", block);
    Check("x64 block -> public fails", blockPub.ExitCode != 0, blockPub.Describe());

    var blockLoop = RunCurl(injector, "x64", $"http://127.0.0.1:{loopPort}/", block);
    Check("x64 block -> loopback works", blockLoop.ExitCode == 0 && blockLoop.Output.Contains("LOOPBACK-OK"), blockLoop.Describe());

    var loop32 = RunCurl(injector, "x86", $"http://127.0.0.1:{loopPort}/", bindActive);
    Check("x86 bind -> loopback", loop32.ExitCode == 0 && loop32.Output.Contains("LOOPBACK-OK"), loop32.Describe());

    var pub32 = RunCurl(injector, "x86", "https://api.ipify.org", bindActive);
    Check("x86 bind -> public HTTPS", pub32.ExitCode == 0 && pub32.Output.Trim().Length >= 7, pub32.Describe());

    // Crash safety: when engine heartbeats stop (engine killed), the shim must fall back to the
    // system route instead of pinning sockets to a stale policy forever.
    if (unrouted is not null)
    {
        var staleRoute = new ResolvedRoute
        {
            Mode = ShimMode.Bind,
            IfIndexV4 = unrouted.PrimaryIfIndex,
            IfIndexV6 = unrouted.PrimaryIfIndex,
            HasV4 = true,
            HasV6 = false,
            AdapterId = unrouted.Id,
            AdapterName = unrouted.Name,
        };
        var staleChannelName = $"NetEngine.Shim.v1.{Environment.ProcessId}.e2e.{Guid.NewGuid():N}";
        using var staleChannel = ShimChannel.CreateOrOpen(staleChannelName);
        staleChannel.Write(true, ShimMode.Bind, staleRoute, skipLocal: true, failClosed: true, bypassVpn: false, ruleName: "E2E-stale");
        var fresh = RunCurl(injector, "x64", "https://api.ipify.org", staleRoute, staleChannelName, staleChannel);
        Check("heartbeat fresh -> unrouted bind fails", fresh.ExitCode != 0, fresh.Describe());
        Console.WriteLine("  waiting 5.5s without heartbeat...");
        await Task.Delay(5500);
        var stale = RunCurl(injector, "x64", "https://api.ipify.org", staleRoute, staleChannelName, staleChannel);
        Check("heartbeat stale -> falls back to system route", stale.ExitCode == 0 && stale.Output.Trim().Length >= 7, stale.Describe());
    }
}
finally
{
    serverCts.Cancel();
    listener.Stop();
    try
    {
        await serverTask;
    }
    catch
    {
        // Ignore.
    }
}

Console.WriteLine(failures == 0 ? "E2E PASSED" : $"E2E FAILED ({failures})");
return failures == 0 ? 0 : 1;

void Check(string name, bool passed, string details)
{
    Console.WriteLine($"{(passed ? "PASS" : "FAIL")}  {name}  [{details}]");
    if (!passed)
    {
        failures++;
    }
}

static CurlResult RunCurl(ShimInjector injector, string arch, string url, ResolvedRoute route, string? existingChannelName = null, ShimChannel? existingChannel = null)
{
    var exe = arch == "x64" ? @"C:\Windows\System32\curl.exe" : @"C:\Windows\SysWOW64\curl.exe";
    var bodyFile = Path.Combine(Path.GetTempPath(), "netengine-e2e-" + Guid.NewGuid().ToString("N") + ".out");
    var mapName = existingChannelName ?? $"NetEngine.Shim.v1.{Environment.ProcessId}.e2e.{Guid.NewGuid():N}";
    var arguments = $"--noproxy * -sS -m 12 -o \"{bodyFile}\" \"{url}\"";
    using var process = ProcessLauncher.StartSuspended(exe, arguments, null);
    ShimChannel? channel = existingChannel;
    var ownsChannel = existingChannel is null;
    var resumed = false;
    try
    {
        if (channel is null)
        {
            channel = ShimChannel.CreateOrOpen(mapName);
            channel.Write(true, route.Mode, route, skipLocal: true, failClosed: true, bypassVpn: false, ruleName: "E2E");
        }

        var result = injector.Inject(process.Pid, exe, mapName);
        if (!result.Success)
        {
            throw new InvalidOperationException($"Injection failed ({arch}, exit {result.ExitCode}): {result.Error}");
        }

        process.Resume();
        resumed = true;

        var exitCode = process.WaitForExit(25_000);
        if (exitCode == -1)
        {
            process.Terminate();
        }

        Thread.Sleep(80);
        var (bound, blocked) = channel.ReadCounters();
        var output = File.Exists(bodyFile) ? File.ReadAllText(bodyFile) : string.Empty;
        return new CurlResult(exitCode, output, bound, blocked);
    }
    finally
    {
        if (!resumed)
        {
            process.Terminate();
        }

        if (ownsChannel)
        {
            channel?.Dispose();
        }

        try { File.Delete(bodyFile); } catch { }
    }
}

sealed record CurlResult(int ExitCode, string Output, long Bound, long Blocked)
{
    public string Describe() => $"exit={ExitCode} out={Output.Trim()} bound={Bound} blocked={Blocked}";
}
