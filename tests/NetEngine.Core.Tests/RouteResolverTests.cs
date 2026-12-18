using NetEngine.Core.Models;
using NetEngine.Core.Routing;
using Xunit;

namespace NetEngine.Core.Tests;

public class RouteResolverTests
{
    internal static AdapterInfo Adapter(
        string id = "tether",
        string name = "Ethernet 4",
        AdapterKind kind = AdapterKind.UsbTether,
        bool vpn = false,
        bool up = true,
        bool available = true,
        int ifV4 = 43,
        int ifV6 = 43,
        bool hasV4 = true,
        bool hasV6 = true) => new()
    {
        Id = id,
        Name = name,
        Description = name,
        Kind = kind,
        IsVpn = vpn,
        IsUp = up,
        IsOperational = up,
        HasGateway = !vpn,
        IPv4Addresses = hasV4 ? new[] { "10.0.0.2" } : Array.Empty<string>(),
        IPv6Addresses = hasV6 ? new[] { "2001:db8::2" } : Array.Empty<string>(),
        IfIndexV4 = ifV4,
        IfIndexV6 = ifV6,
        IsEligible = up,
        IsActive = up,
        IsAvailable = up && available,
        StatusReason = up ? "В сети" : "Не подключён",
    };

    private static AppRule AdapterRule(string adapterId = "tether") => new()
    {
        Name = "Test",
        TargetKind = RouteTargetKind.Adapter,
        AdapterId = adapterId,
        Fallback = FallbackMode.Block,
        BypassVpn = true,
    };

    [Fact]
    public void Adapter_up_binds_to_both_interfaces()
    {
        var rule = AdapterRule();
        var adapters = new[] { Adapter() };

        var route = RouteResolver.Resolve(rule, adapters, vpnActive: false);

        Assert.Equal(ShimMode.Bind, route.Mode);
        Assert.Equal(43, route.IfIndexV4);
        Assert.Equal(43, route.IfIndexV6);
        Assert.True(route.HasV4);
        Assert.True(route.HasV6);
        Assert.Equal("Ethernet 4", route.AdapterName);
        Assert.False(route.UsedFallback);
    }

    [Fact]
    public void Keeps_interface_index_for_family_without_addresses_to_fail_closed()
    {
        var rule = AdapterRule();
        var adapters = new[] { Adapter(hasV4: true, hasV6: false, ifV4: 43, ifV6: 43) };

        var route = RouteResolver.Resolve(rule, adapters, vpnActive: false);

        Assert.Equal(ShimMode.Bind, route.Mode);
        Assert.False(route.HasV6);
        Assert.Equal(43, route.IfIndexV6);
    }

    [Fact]
    public void Missing_adapter_with_block_fallback_blocks()
    {
        var route = RouteResolver.Resolve(AdapterRule(), Array.Empty<AdapterInfo>(), vpnActive: false);

        Assert.Equal(ShimMode.Block, route.Mode);
        Assert.False(route.BlockedByVpnBypass);
        Assert.Contains("не найдена", route.Reason);
    }

    [Fact]
    public void Unavailable_adapter_with_system_fallback_uses_system_when_no_vpn()
    {
        var rule = AdapterRule();
        rule.Fallback = FallbackMode.System;
        rule.BypassVpn = false;
        var adapters = new[] { Adapter(up: false) };

        var route = RouteResolver.Resolve(rule, adapters, vpnActive: false);

        Assert.Equal(ShimMode.System, route.Mode);
        Assert.True(route.UsedFallback);
    }

    [Fact]
    public void BypassVpn_converts_system_fallback_into_block_when_vpn_is_active()
    {
        var rule = AdapterRule();
        rule.Fallback = FallbackMode.System;
        rule.BypassVpn = true;
        var adapters = new[]
        {
            Adapter(up: false),
            Adapter(id: "vpn", name: "WARP", kind: AdapterKind.Vpn, vpn: true, ifV4: 27, ifV6: 27, hasV4: true, hasV6: false),
        };

        Assert.True(RouteResolver.IsVpnActive(adapters));
        var route = RouteResolver.Resolve(rule, adapters, vpnActive: true);

        Assert.Equal(ShimMode.Block, route.Mode);
        Assert.True(route.BlockedByVpnBypass);
        Assert.Contains("обход VPN", route.Reason);
    }

    [Fact]
    public void BypassVpn_still_uses_system_fallback_when_vpn_is_inactive()
    {
        var rule = AdapterRule();
        rule.Fallback = FallbackMode.System;
        rule.BypassVpn = true;
        var adapters = new[] { Adapter(up: false), Adapter(id: "vpn", name: "WARP", kind: AdapterKind.Vpn, vpn: true, up: false) };

        var route = RouteResolver.Resolve(rule, adapters, vpnActive: false);

        Assert.Equal(ShimMode.System, route.Mode);
        Assert.False(route.BlockedByVpnBypass);
    }

    [Fact]
    public void Fallback_adapter_is_used_when_primary_is_down()
    {
        var rule = AdapterRule();
        rule.Fallback = FallbackMode.Adapter;
        rule.FallbackAdapterId = "wifi";
        var adapters = new[]
        {
            Adapter(up: false, available: false),
            Adapter(id: "wifi", name: "Wi-Fi", kind: AdapterKind.WiFi, ifV4: 15, ifV6: 15, hasV6: false),
        };

        var route = RouteResolver.Resolve(rule, adapters, vpnActive: true);

        Assert.Equal(ShimMode.Bind, route.Mode);
        Assert.True(route.UsedFallback);
        Assert.Equal(15, route.IfIndexV4);
        Assert.Equal("Wi-Fi", route.AdapterName);
    }

    [Fact]
    public void Fallback_adapter_that_equals_primary_or_is_down_blocks()
    {
        var rule = AdapterRule();
        rule.Fallback = FallbackMode.Adapter;
        rule.FallbackAdapterId = "tether";
        var adapters = new[] { Adapter(up: false, available: false) };

        Assert.Equal(ShimMode.Block, RouteResolver.Resolve(rule, adapters, vpnActive: false).Mode);

        rule.FallbackAdapterId = "other";
        adapters = new[] { Adapter(up: false, available: false), Adapter(id: "other", up: false, available: false) };
        Assert.Equal(ShimMode.Block, RouteResolver.Resolve(rule, adapters, vpnActive: false).Mode);
    }

    [Fact]
    public void Probe_failure_makes_an_up_adapter_unusable()
    {
        var rule = AdapterRule();
        var adapters = new[] { Adapter(up: true, available: false) };

        var route = RouteResolver.Resolve(rule, adapters, vpnActive: false);

        Assert.Equal(ShimMode.Block, route.Mode);
        Assert.Contains("недоступна", route.Reason);
    }

    [Fact]
    public void System_and_block_targets_resolve_without_adapters()
    {
        var system = new AppRule { Name = "Sys", TargetKind = RouteTargetKind.System };
        var block = new AppRule { Name = "Block", TargetKind = RouteTargetKind.Block };

        Assert.Equal(ShimMode.System, RouteResolver.Resolve(system, Array.Empty<AdapterInfo>(), true).Mode);
        Assert.Equal(ShimMode.Block, RouteResolver.Resolve(block, Array.Empty<AdapterInfo>(), true).Mode);
    }

    [Fact]
    public void Signature_changes_when_route_changes()
    {
        var a = RouteResolver.Resolve(AdapterRule(), new[] { Adapter() }, vpnActive: false);
        var b = RouteResolver.Resolve(AdapterRule(), new[] { Adapter(up: false) }, vpnActive: false);
        Assert.NotEqual(a.Signature, b.Signature);
    }
}
