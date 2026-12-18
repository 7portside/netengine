using System.Net.NetworkInformation;
using System.Text;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;
using NetEngine.Core.Services;
using Xunit;

namespace NetEngine.Core.Tests;

public class AppRuleTests
{
    [Fact]
    public void Normalize_splits_names_adds_exe_and_deduplicates()
    {
        var rule = new AppRule
        {
            Name = "  Steam  ",
            ProcessNames = new List<string> { "Steam", "steam.exe; steamwebhelper ", "STEAM.EXE", "gameoverlayui*.EXE" },
        };

        rule.Normalize();

        Assert.Equal("Steam", rule.Name);
        Assert.Equal(new[] { "steam.exe", "steamwebhelper.exe", "gameoverlayui*.exe" }, rule.ProcessNames);
    }

    [Fact]
    public void Normalize_derives_process_name_from_executable()
    {
        var rule = new AppRule { Name = "App", ExecutablePath = @"C:\Apps\MyApp.exe" };
        rule.Normalize();
        Assert.Equal(new[] { "myapp.exe" }, rule.ProcessNames);
    }

    [Fact]
    public void Non_adapter_target_clears_adapter_specific_fields()
    {
        var rule = new AppRule
        {
            Name = "Sys",
            TargetKind = RouteTargetKind.System,
            AdapterId = "x",
            AdapterNameHint = "Y",
            BypassVpn = true,
            Fallback = FallbackMode.Adapter,
            FallbackAdapterId = "z",
            ProcessNames = { "a.exe" },
        };

        rule.Normalize();

        Assert.Equal(string.Empty, rule.AdapterId);
        Assert.False(rule.BypassVpn);
        Assert.Equal(FallbackMode.Block, rule.Fallback);
        Assert.Equal(string.Empty, rule.FallbackAdapterId);
    }

    [Fact]
    public void Validation_reports_missing_fields_and_wildcard_all()
    {
        var rule = new AppRule { Name = " ", ProcessNames = { "*" }, TargetKind = RouteTargetKind.Adapter };
        var errors = rule.Validate();
        Assert.Contains(errors, e => e.Contains("название", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(errors, e => e.Contains("«*»"));
        Assert.Contains(errors, e => e.Contains("Выберите сеть"));
    }

    [Fact]
    public void Valid_adapter_rule_has_no_errors()
    {
        var rule = new AppRule { Name = "Torrents", ProcessNames = { "qbittorrent.exe" }, AdapterId = "a", Fallback = FallbackMode.Block };
        Assert.Empty(rule.Validate());
    }

    [Fact]
    public void Settings_normalize_clamps_intervals_and_cleans_lists()
    {
        var settings = new AppSettings
        {
            ProcessScanIntervalMs = 1,
            NetworkScanIntervalMs = 999999,
            ProbeIntervalSeconds = 0,
            ProbeTimeoutMs = 10,
            ProbeTargetsV4 = new List<string> { " 1.1.1.1:443 ", "", "1.1.1.1:443" },
            VpnPatterns = new List<string> { " vpn ", "VPN", "" },
        };

        settings.Normalize();

        Assert.Equal(250, settings.ProcessScanIntervalMs);
        Assert.Equal(30_000, settings.NetworkScanIntervalMs);
        Assert.Equal(5, settings.ProbeIntervalSeconds);
        Assert.Equal(250, settings.ProbeTimeoutMs);
        Assert.Equal(new[] { "1.1.1.1:443" }, settings.ProbeTargetsV4);
        Assert.Equal(new[] { "vpn" }, settings.VpnPatterns);
    }
}

public class ProcessMatcherTests
{
    private static ProcessInfo Proc(string name, string path = "", int pid = 100) => new()
    {
        Pid = pid,
        Name = name,
        Path = path,
        PathAccessible = path.Length > 0,
        CreationTimeFileTime = 123,
    };

    [Theory]
    [InlineData("steam.exe", "steam.exe", true)]
    [InlineData("steam.exe", "STEAM.EXE", true)]
    [InlineData("steam*.exe", "steamwebhelper.exe", true)]
    [InlineData("gameoverlayui?.exe", "gameoverlayui64.exe", false)]
    [InlineData("gameoverlayui??.exe", "gameoverlayui64.exe", true)]
    [InlineData("steam.exe", "steamwebhelper.exe", false)]
    [InlineData("*.exe", "anything.exe", true)]
    public void Wildcard_matching(string pattern, string text, bool expected)
    {
        Assert.Equal(expected, ProcessMatcher.WildcardMatch(pattern, text));
    }

    [Fact]
    public void Exact_path_or_process_name_matches()
    {
        var rule = new AppRule { Name = "X", Enabled = true, ProcessNames = { "myapp.exe" }, ExecutablePath = @"C:\Apps\MyApp.exe" };
        Assert.True(ProcessMatcher.Matches(rule, Proc("myapp.exe", @"C:\Apps\MyApp.exe")));
        Assert.True(ProcessMatcher.Matches(rule, Proc("other.exe", @"C:\Apps\MyApp.exe")));
        Assert.False(ProcessMatcher.Matches(rule, Proc("other.exe", @"C:\Other\Other.exe")));
    }

    [Fact]
    public void Disabled_rule_never_matches()
    {
        var rule = new AppRule { Name = "X", Enabled = false, ProcessNames = { "a.exe" } };
        Assert.False(ProcessMatcher.Matches(rule, Proc("a.exe")));
    }

    [Fact]
    public void First_enabled_rule_wins()
    {
        var rules = new List<AppRule>
        {
            new() { Name = "Disabled", Enabled = false, ProcessNames = { "steam.exe" } },
            new() { Name = "Steam", Enabled = true, ProcessNames = { "steam.exe" } },
            new() { Name = "All", Enabled = true, ProcessNames = { "steam*.exe" } },
        };

        var winner = ProcessMatcher.FindRule(rules, Proc("steam.exe"));
        Assert.Equal("Steam", winner?.Name);
    }

    [Fact]
    public void Conflicts_detected_for_overlapping_rules_only_when_enabled()
    {
        var rules = new List<AppRule>
        {
            new() { Name = "Steam", Enabled = true, ProcessNames = { "steam.exe" } },
            new() { Name = "Wild", Enabled = true, ProcessNames = { "steam*.exe" } },
            new() { Name = "Disabled", Enabled = false, ProcessNames = { "steam.exe" } },
            new() { Name = "Other", Enabled = true, ProcessNames = { "qbittorrent.exe" } },
        };

        var conflicts = ProcessMatcher.FindConflicts(rules);

        var c = Assert.Single(conflicts);
        Assert.Equal("Steam", c.First.Name);
        Assert.Equal("Wild", c.Second.Name);
    }
}

public class AdapterClassifierTests
{
    private static readonly IReadOnlyList<string> Patterns = new AppSettings().VpnPatterns;

    [Fact]
    public void Phone_tether_is_not_vpn()
    {
        var (kind, isVpn, _) = AdapterClassifier.Classify("Ethernet 4", "Remote NDIS Compatible Device #2", NetworkInterfaceType.Ethernet, Patterns);
        Assert.Equal(AdapterKind.UsbTether, kind);
        Assert.False(isVpn);
    }

    [Fact]
    public void Wintun_with_vpn_name_is_vpn()
    {
        var (kind, isVpn, _) = AdapterClassifier.Classify("WARP", "Wintun Userspace Tunnel", NetworkInterfaceType.Ethernet, Patterns);
        Assert.Equal(AdapterKind.Vpn, kind);
        Assert.True(isVpn);
    }

    [Fact]
    public void Tunnel_adapters_from_virtual_list_are_not_marked_as_vpn()
    {
        var (kind, isVpn, _) = AdapterClassifier.Classify("6to4 Adapter", "Microsoft 6to4 Adapter", NetworkInterfaceType.Tunnel, Patterns);
        Assert.Equal(AdapterKind.Virtual, kind);
        Assert.False(isVpn);

        var (kind2, isVpn2, _) = AdapterClassifier.Classify("Teredo Tunneling Pseudo-Interface", "Teredo Tunneling Pseudo-Interface", NetworkInterfaceType.Tunnel, Patterns);
        Assert.Equal(AdapterKind.Virtual, kind2);
        Assert.False(isVpn2);
    }

    [Fact]
    public void Regular_adapters_are_classified()
    {
        Assert.Equal(AdapterKind.WiFi, AdapterClassifier.Classify("Wi-Fi", "Intel Wi-Fi 6", NetworkInterfaceType.Wireless80211, Patterns).Kind);
        Assert.Equal(AdapterKind.Ethernet, AdapterClassifier.Classify("Ethernet", "Realtek PCIe GbE", NetworkInterfaceType.Ethernet, Patterns).Kind);
    }

    [Fact]
    public void Ndis_filter_miniports_are_detected_as_service_interfaces()
    {
        Assert.True(AdapterClassifier.IsFilterInterface("Беспроводная сеть 2-QoS Packet Scheduler-0000", "QoS Packet Scheduler"));
        Assert.True(AdapterClassifier.IsFilterInterface("Ethernet-WFP 802.3 MAC Layer LightWeight Filter-0000", "WFP 802.3 MAC Layer LightWeight Filter"));
        Assert.True(AdapterClassifier.IsFilterInterface("Wi-Fi-Native WiFi Filter Driver-0000", "Native WiFi Filter Driver"));
        Assert.False(AdapterClassifier.IsFilterInterface("Ethernet 4", "Remote NDIS Compatible Device #2"));
    }
}

public class ProbeTargetTests
{
    [Theory]
    [InlineData("1.1.1.1:443", "1.1.1.1", 443, true)]
    [InlineData("8.8.8.8", "8.8.8.8", 443, true)]
    [InlineData("[2606:4700:4700::1111]:443", "2606:4700:4700::1111", 443, true)]
    [InlineData("dns.google:853", "dns.google", 853, true)]
    [InlineData("1.1.1.1:0", null, 0, false)]
    [InlineData("1.1.1.1:70000", null, 0, false)]
    [InlineData("", null, 0, false)]
    [InlineData("[broken", null, 0, false)]
    public void Parse_targets(string text, string? host, int port, bool expected)
    {
        var ok = ProbeTarget.TryParse(text, out var target);
        Assert.Equal(expected, ok);
        if (expected)
        {
            Assert.Equal(host, target.Host);
            Assert.Equal(port, target.Port);
        }
    }
}

public class ShimChannelTests
{
    [Fact]
    public void Layout_matches_native_header_and_write_is_consistent()
    {
        Assert.Equal(128, ShimChannel.OffAdapterName);
        Assert.Equal(256, ShimChannel.OffAdapterGuid);
        Assert.Equal(384, ShimChannel.OffRuleName);
        Assert.Equal(640, ShimChannel.OffRuleName + ShimChannel.RuleNameChars * 2);
        Assert.Equal(80, ShimChannel.OffHeartbeatTick);

        var name = $"NetEngine.Shim.test.{Guid.NewGuid():N}";
        using var channel = ShimChannel.CreateOrOpen(name);
        var route = new ResolvedRoute
        {
            Mode = ShimMode.Bind,
            IfIndexV4 = 43,
            IfIndexV6 = 43,
            HasV4 = true,
            HasV6 = true,
            AdapterId = "{guid}",
            AdapterName = "Ethernet 4",
        };

        channel.Write(true, ShimMode.Bind, route, skipLocal: true, failClosed: true, bypassVpn: true, ruleName: "Торренты");

        using var file = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(name);
        using var view = file.CreateViewAccessor(0, ShimChannel.MapSize, System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read);
        Assert.Equal(ShimChannel.Magic, view.ReadUInt32(ShimChannel.OffMagic));
        Assert.Equal(ShimChannel.Version, view.ReadUInt32(ShimChannel.OffVersion));
        Assert.Equal(1, view.ReadInt32(ShimChannel.OffActive));
        Assert.Equal((int)ShimMode.Bind, view.ReadInt32(ShimChannel.OffMode));
        Assert.Equal(43, view.ReadInt32(ShimChannel.OffIfIndexV4));
        Assert.Equal(43, view.ReadInt32(ShimChannel.OffIfIndexV6));
        Assert.Equal(1, view.ReadInt32(ShimChannel.OffSkipLocal));
        Assert.Equal(1, view.ReadInt32(ShimChannel.OffFailClosed));
        Assert.Equal(1, view.ReadInt32(ShimChannel.OffBypassVpn));
        Assert.Equal(0, view.ReadInt64(ShimChannel.OffGeneration) % 2);

        var before = view.ReadInt64(ShimChannel.OffHeartbeatTick);
        Assert.True(before > 0);
        Thread.Sleep(20);
        channel.TouchHeartbeat();
        var after = view.ReadInt64(ShimChannel.OffHeartbeatTick);
        Assert.True(after >= before);

        var adapterChars = new char[ShimChannel.AdapterNameChars];
        view.ReadArray(ShimChannel.OffAdapterName, adapterChars, 0, adapterChars.Length);
        Assert.StartsWith("Ethernet 4", new string(adapterChars).TrimEnd('\0'));

        var ruleChars = new char[ShimChannel.RuleNameChars];
        view.ReadArray(ShimChannel.OffRuleName, ruleChars, 0, ruleChars.Length);
        Assert.StartsWith("Торренты", new string(ruleChars).TrimEnd('\0'));

        channel.Write(false, ShimMode.System, null, skipLocal: true, failClosed: true, bypassVpn: false, ruleName: string.Empty);
        Assert.Equal(0, view.ReadInt32(ShimChannel.OffActive));
        Assert.Equal(0, view.ReadInt32(ShimChannel.OffMode));
        Assert.Equal(0, view.ReadInt32(ShimChannel.OffIfIndexV4));
        Assert.Equal(0, view.ReadInt64(ShimChannel.OffGeneration) % 2);
    }
}
