using NetEngine.Core.Interop;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;
using NetEngine.Core.Services;
using Xunit;

namespace NetEngine.Core.Tests;

public class DefaultRouteSettingsTests
{
    [Fact]
    public void Normalize_disables_feature_without_target_adapter()
    {
        var settings = new DefaultRouteSettings { Enabled = true, AdapterId = "  ", AdapterNameHint = "Wi-Fi", Fallback = FallbackMode.Adapter, FallbackAdapterId = "" };
        settings.Normalize();

        Assert.False(settings.Enabled);
        Assert.Equal(string.Empty, settings.AdapterNameHint);
        Assert.Equal(FallbackMode.System, settings.Fallback);
        Assert.Equal(string.Empty, settings.FallbackAdapterId);
    }

    [Fact]
    public void ToRule_uses_adapter_target_and_resolves_like_a_rule()
    {
        var settings = new DefaultRouteSettings
        {
            Enabled = true,
            AdapterId = "wifi",
            AdapterNameHint = "Wi-Fi",
            Fallback = FallbackMode.System,
            FailClosed = true,
        };
        var adapters = new[]
        {
            RouteResolverTests.Adapter(id: "eth", name: "Ethernet", kind: AdapterKind.Ethernet, ifV4: 43, ifV6: 43, hasV6: false),
            RouteResolverTests.Adapter(id: "wifi", name: "Wi-Fi", kind: AdapterKind.WiFi, ifV4: 15, ifV6: 15, hasV6: false),
        };

        var rule = settings.ToRule();
        var route = RouteResolver.Resolve(rule, adapters, vpnActive: false);

        Assert.Equal(RouteTargetKind.Adapter, rule.TargetKind);
        Assert.Equal("wifi", rule.AdapterId);
        Assert.Equal(ShimMode.Bind, route.Mode);
        Assert.Equal(15, route.IfIndexV4);
        Assert.Equal("Wi-Fi", route.AdapterName);
        Assert.False(route.UsedFallback);
    }

    [Fact]
    public void Fallback_policy_is_honoured_when_target_is_down()
    {
        var down = new DefaultRouteSettings
        {
            Enabled = true,
            AdapterId = "wifi",
            AdapterNameHint = "Wi-Fi",
            Fallback = FallbackMode.Block,
        };
        var adapters = new[]
        {
            RouteResolverTests.Adapter(id: "eth", name: "Ethernet", kind: AdapterKind.Ethernet, ifV4: 43, ifV6: 43, hasV6: false),
            RouteResolverTests.Adapter(id: "wifi", name: "Wi-Fi", kind: AdapterKind.WiFi, up: false, available: false, ifV4: 15, ifV6: 15, hasV6: false),
        };

        Assert.Equal(ShimMode.Block, RouteResolver.Resolve(down.ToRule(), adapters, false).Mode);

        down.Fallback = FallbackMode.System;
        var system = RouteResolver.Resolve(down.ToRule(), adapters, false);
        Assert.Equal(ShimMode.System, system.Mode);
        Assert.True(system.UsedFallback);

        down.Fallback = FallbackMode.Adapter;
        down.FallbackAdapterId = "eth";
        down.FallbackAdapterNameHint = "Ethernet";
        var fallback = RouteResolver.Resolve(down.ToRule(), adapters, false);
        Assert.Equal(ShimMode.Bind, fallback.Mode);
        Assert.Equal(43, fallback.IfIndexV4);
        Assert.Equal("Ethernet", fallback.AdapterName);
        Assert.True(fallback.UsedFallback);
    }

    [Fact]
    public void AppSettings_clone_and_normalize_include_default_route()
    {
        var original = new AppSettings
        {
            DefaultRoute = new DefaultRouteSettings { Enabled = true, AdapterId = "wifi", AdapterNameHint = "Wi-Fi", FailClosed = false },
        };

        var clone = original.Clone();
        Assert.NotSame(original.DefaultRoute, clone.DefaultRoute);
        Assert.Equal("wifi", clone.DefaultRoute.AdapterId);
        Assert.False(clone.DefaultRoute.FailClosed);

        clone.DefaultRoute.Enabled = false;
        Assert.True(original.DefaultRoute.Enabled);

        var broken = new AppSettings { DefaultRoute = null! };
        broken.Normalize();
        Assert.NotNull(broken.DefaultRoute);
        Assert.False(broken.DefaultRoute.Enabled);
    }

    [Fact]
    public void Default_process_filter_skips_shell_and_critical_processes()
    {
        Assert.True(DefaultProcessFilter.IsExcludedProcessName("explorer.exe"));
        Assert.True(DefaultProcessFilter.IsExcludedProcessName("SearchHost.exe"));
        Assert.True(DefaultProcessFilter.IsExcludedProcessName("lsass.exe"));
        Assert.True(DefaultProcessFilter.IsExcludedProcessName(""));
        Assert.False(DefaultProcessFilter.IsExcludedProcessName("browser.exe"));
        Assert.False(DefaultProcessFilter.IsExcludedProcessName("steam.exe"));
        Assert.False(DefaultProcessFilter.IsExcludedProcessName("curl.exe"));
        Assert.False(DefaultProcessFilter.IsExcludedProcessName("steamwebhelper.exe"));
    }

    [Fact]
    public void Current_process_is_owned_by_current_user()
    {
        Assert.True(ProcessOwnership.IsCurrentUser(Environment.ProcessId));
        Assert.False(ProcessOwnership.IsCurrentUser(4)); // System
    }
}

public class EngineDefaultRouteTests
{
    private static readonly AdapterInfo Ethernet = RouteResolverTests.Adapter(
        id: "eth", name: "Ethernet", kind: AdapterKind.Ethernet, ifV4: 43, ifV6: 43, hasV6: false);
    private static readonly AdapterInfo WiFiUp = RouteResolverTests.Adapter(
        id: "wifi", name: "Wi-Fi", kind: AdapterKind.WiFi, ifV4: 15, ifV6: 15, hasV6: false);
    private static readonly AdapterInfo WiFiDown = RouteResolverTests.Adapter(
        id: "wifi", name: "Wi-Fi", kind: AdapterKind.WiFi, up: false, available: false, ifV4: 15, ifV6: 15, hasV6: false);

    private sealed class FakeProcessMonitor : ProcessMonitor
    {
        public List<ProcessInfo> Processes { get; } = new();
        public override IReadOnlyList<ProcessInfo> Scan() => Processes.ToList();
    }

    private sealed class FakeInjector : ShimInjector
    {
        public List<int> InjectedPids { get; } = new();
        public HashSet<int> FailingPids { get; } = new();

        public FakeInjector(LogService log) : base(log, Path.Combine(Path.GetTempPath(), "netengine-fake-native"))
        {
        }

        public override bool IsAvailable => true;

        public override InjectionResult Inject(int pid, string targetExecutablePath, string mappingName, bool debugShim = false)
        {
            InjectedPids.Add(pid);
            return FailingPids.Contains(pid)
                ? InjectionResult.Fail(13, "fake injection failure")
                : InjectionResult.Ok();
        }
    }

    private static ProcessInfo Proc(int pid, string name, long creation = 100) => new()
    {
        Pid = pid,
        Name = name,
        Path = $@"C:\Fake\{name}",
        PathAccessible = true,
        CreationTimeFileTime = creation,
    };

    private static AppRule SteamRule() => new()
    {
        Name = "Steam",
        ProcessNames = { "steam.exe" },
        TargetKind = RouteTargetKind.Adapter,
        AdapterId = "eth",
        AdapterNameHint = "Ethernet",
        Fallback = FallbackMode.Block,
        FailClosed = true,
        AutoAttach = true,
    };

    private static DefaultRouteSettings DefaultToWifi(FallbackMode fallback = FallbackMode.Block) => new()
    {
        Enabled = true,
        AdapterId = "wifi",
        AdapterNameHint = "Wi-Fi",
        Fallback = fallback,
        FailClosed = true,
    };

    private sealed class Harness : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "netengine-engine-test-" + Guid.NewGuid().ToString("N"));
        public AppPaths Paths { get; }
        public LogService Log { get; }
        public RuleStore Rules { get; }
        public FakeProcessMonitor Monitor { get; } = new();
        public FakeInjector Injector { get; }
        public List<AdapterInfo> Adapters { get; }
        public AppSettings Settings { get; }
        public EngineService Engine { get; }
        public RuntimeSnapshot LastSnapshot { get; private set; } = new();

        public Harness(bool failDefaultAndExplicit = false)
        {
            Paths = new AppPaths(Dir);
            Log = new LogService(Paths);
            var config = new ConfigStore(Paths, Log);
            Rules = new RuleStore(config, Log);
            Injector = new FakeInjector(Log);
            Adapters = new List<AdapterInfo> { Ethernet, WiFiUp };
            Settings = new AppSettings
            {
                RequireInternetProbe = false,
                ProcessScanIntervalMs = 60_000,
                NetworkScanIntervalMs = 60_000,
                DefaultRoute = DefaultToWifi(),
            };

            Rules.Add(SteamRule());
            Monitor.Processes.AddRange(new[]
            {
                Proc(9001, "browser.exe"),
                Proc(9002, "steam.exe"),
                Proc(9003, "explorer.exe"),
                Proc(9004, "some-service.exe"),
            });

            // The engine needs a NetworkMonitorService instance, but adapters come from adaptersProvider().
            Network = new NetworkMonitorService(new LogService(new AppPaths(Path.Combine(Dir, "net-aux"))), new AppSettings { RequireInternetProbe = false });
            if (failDefaultAndExplicit)
            {
                Injector.FailingPids.Add(9001);
                Injector.FailingPids.Add(9002);
            }

            Engine = new EngineService(
                Log,
                Rules,
                Network,
                Injector,
                Settings,
                Monitor,
                adaptersProvider: () => Adapters.ToList(),
                currentUserCheck: pid => pid != 9004);
            Engine.RuntimeUpdated += snapshot => LastSnapshot = snapshot;
        }

        public NetworkMonitorService Network { get; }

        public AttachmentInfo? Attachment(int pid) => Engine.CurrentAttachments.FirstOrDefault(a => a.Pid == pid);

        public void Dispose()
        {
            Engine.Dispose();
            Network.Dispose();
            Log.Dispose();
            try
            {
                Directory.Delete(Dir, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    [Fact]
    public void Explicit_rule_wins_and_other_user_apps_use_default_route()
    {
        using var h = new Harness();
        h.Engine.Start();

        var steam = h.Attachment(9002);
        Assert.NotNull(steam);
        Assert.False(steam!.IsDefaultRoute);
        Assert.Equal(h.Rules.Rules.Single().Id, steam.RuleId);
        Assert.Equal(ShimMode.Bind, steam.Mode);
        Assert.Equal("Ethernet", steam.AdapterName);

        var browser = h.Attachment(9001);
        Assert.NotNull(browser);
        Assert.True(browser!.IsDefaultRoute);
        Assert.Null(browser.RuleId);
        Assert.Equal(ShimMode.Bind, browser.Mode);
        Assert.Equal("Wi-Fi", browser.AdapterName);

        // Shell helper and a process that does not belong to the current user are never injected.
        Assert.Null(h.Attachment(9003));
        Assert.Null(h.Attachment(9004));
        Assert.DoesNotContain(9003, h.Injector.InjectedPids);
        Assert.DoesNotContain(9004, h.Injector.InjectedPids);
        Assert.Contains(9001, h.Injector.InjectedPids);
        Assert.Contains(9002, h.Injector.InjectedPids);
        Assert.Equal(2, h.LastSnapshot.Attachments.Count);
        Assert.Contains(h.LastSnapshot.Attachments, a => a.IsDefaultRoute && a.Pid == 9001);

        // A process started later is picked up by the catch-all on the next pass.
        h.Monitor.Processes.Add(Proc(9006, "notes.exe"));
        h.Engine.UpdateSettings(h.Settings);
        var notes = h.Attachment(9006);
        Assert.NotNull(notes);
        Assert.True(notes!.IsDefaultRoute);
        Assert.Equal("Wi-Fi", notes.AdapterName);
    }

    [Fact]
    public void Default_route_follows_adapter_health_then_reverts_to_system_when_disabled()
    {
        using var h = new Harness();
        h.Engine.Start();
        Assert.Equal(ShimMode.Bind, h.Attachment(9001)!.Mode);

        // Wi-Fi disappears: fallback=Block stops unmatched apps, explicit Steam keeps Ethernet.
        h.Adapters[1] = WiFiDown;
        h.Engine.UpdateSettings(h.Settings);
        var browserBlocked = h.Attachment(9001)!;
        Assert.Equal(ShimMode.Block, browserBlocked.Mode);
        Assert.True(browserBlocked.IsDefaultRoute);
        Assert.Equal(ShimMode.Bind, h.Attachment(9002)!.Mode);
        Assert.Equal("Ethernet", h.Attachment(9002)!.AdapterName);

        // Fallback=System -> unmatched apps use the Windows route while Wi-Fi is away.
        var systemFallback = h.Settings.Clone();
        systemFallback.DefaultRoute.Fallback = FallbackMode.System;
        h.Engine.UpdateSettings(systemFallback);
        Assert.Equal(ShimMode.System, h.Attachment(9001)!.Mode);
        Assert.True(h.Attachment(9001)!.IsDefaultRoute);

        // Wi-Fi returns -> default attachments bind to it again.
        h.Adapters[1] = WiFiUp;
        h.Engine.UpdateSettings(systemFallback);
        Assert.Equal(ShimMode.Bind, h.Attachment(9001)!.Mode);
        Assert.Equal("Wi-Fi", h.Attachment(9001)!.AdapterName);

        // Disabling the catch-all moves unmatched processes to the system route, explicit rules stay.
        var disabled = systemFallback.Clone();
        disabled.DefaultRoute.Enabled = false;
        h.Engine.UpdateSettings(disabled);
        var browserSystem = h.Attachment(9001)!;
        Assert.Equal(ShimMode.System, browserSystem.Mode);
        Assert.False(browserSystem.IsDefaultRoute);
        Assert.Null(browserSystem.RuleId);
        var steam = h.Attachment(9002)!;
        Assert.Equal(ShimMode.Bind, steam.Mode);
        Assert.Equal("Ethernet", steam.AdapterName);
        Assert.False(steam.IsDefaultRoute);
    }

    [Fact]
    public void Background_injection_failures_are_hidden_but_explicit_rule_failures_are_visible()
    {
        using var h = new Harness(failDefaultAndExplicit: true);
        h.Engine.Start();

        Assert.Null(h.Attachment(9001));
        Assert.Null(h.Attachment(9002));
        Assert.NotEmpty(h.LastSnapshot.Failures);
        var failure = Assert.Single(h.LastSnapshot.Failures);
        Assert.Equal(9002, failure.Pid);
        Assert.Equal(h.Rules.Rules.Single().Id, failure.RuleId);
    }
}
