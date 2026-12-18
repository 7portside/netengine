using NetEngine.Core.Models;

namespace NetEngine.Core.Routing;

/// <summary>
/// Pure routing decision logic: no I/O, easy to unit test.
/// The engine continuously resolves every rule and mirrors the result into the shim's shared memory.
/// </summary>
public static class RouteResolver
{
    public static ResolvedRoute Resolve(AppRule rule, IReadOnlyList<AdapterInfo> adapters, bool vpnActive)
    {
        switch (rule.TargetKind)
        {
            case RouteTargetKind.System:
                return new ResolvedRoute
                {
                    Mode = ShimMode.System,
                    Reason = "Системный маршрут",
                };

            case RouteTargetKind.Block:
                return new ResolvedRoute
                {
                    Mode = ShimMode.Block,
                    Reason = "Заблокировано правилом",
                };

            case RouteTargetKind.Adapter:
                break;

            default:
                return new ResolvedRoute { Mode = ShimMode.System, Reason = "Системный маршрут" };
        }

        var target = FindAdapter(adapters, rule.AdapterId);
        if (target is not null && IsUsable(target, forRouting: true))
        {
            return Bind(target, usedFallback: false);
        }

        var targetLabel = target?.Name ?? (string.IsNullOrWhiteSpace(rule.AdapterNameHint) ? "выбранная сеть" : rule.AdapterNameHint);
        var missingReason = target is null
            ? $"Сеть «{targetLabel}» не найдена"
            : $"Сеть «{target.Name}» недоступна";

        var fallback = rule.Fallback;

        // "Bypass VPN" is a kill-switch promise: if the system route leads to an active VPN,
        // never silently fall back into it when the chosen adapter disappears.
        if (fallback == FallbackMode.System && rule.BypassVpn && vpnActive)
        {
            return new ResolvedRoute
            {
                Mode = ShimMode.Block,
                BlockedByVpnBypass = true,
                Reason = $"{missingReason}; обход VPN: системный маршрут ведёт в VPN, трафик остановлен",
            };
        }

        switch (fallback)
        {
            case FallbackMode.System:
                return new ResolvedRoute
                {
                    Mode = ShimMode.System,
                    UsedFallback = true,
                    Reason = $"{missingReason}; используется системный маршрут",
                };

            case FallbackMode.Adapter:
                var fallbackAdapter = FindAdapter(adapters, rule.FallbackAdapterId);
                if (fallbackAdapter is not null &&
                    !string.Equals(fallbackAdapter.Id, rule.AdapterId, StringComparison.OrdinalIgnoreCase) &&
                    IsUsable(fallbackAdapter, forRouting: true))
                {
                    var bound = Bind(fallbackAdapter, usedFallback: true);
                    return bound with { Reason = $"{missingReason}; резервная сеть «{fallbackAdapter.Name}»" };
                }

                var fallbackLabel = string.IsNullOrWhiteSpace(rule.FallbackAdapterNameHint)
                    ? "резервная сеть"
                    : $"резервная сеть «{rule.FallbackAdapterNameHint}»";
                return new ResolvedRoute
                {
                    Mode = ShimMode.Block,
                    Reason = $"{missingReason}; {fallbackLabel} тоже недоступна — трафик остановлен",
                };

            case FallbackMode.Block:
            default:
                return new ResolvedRoute
                {
                    Mode = ShimMode.Block,
                    Reason = $"{missingReason}; трафик остановлен (резервный режим — блокировка)",
                };
        }
    }

    public static AdapterInfo? FindAdapter(IReadOnlyList<AdapterInfo> adapters, string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return adapters.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>An adapter can be used as a binding target when it is up, configured and (if required) passes the internet probe.</summary>
    public static bool IsUsable(AdapterInfo adapter, bool forRouting)
    {
        if (!adapter.IsEligible || !adapter.IsActive)
        {
            return false;
        }

        if (adapter.PrimaryIfIndex <= 0)
        {
            return false;
        }

        return forRouting ? adapter.IsAvailable : true;
    }

    public static bool IsVpnActive(IReadOnlyList<AdapterInfo> adapters) =>
        adapters.Any(a => a.IsVpn && a.IsActive);

    private static ResolvedRoute Bind(AdapterInfo adapter, bool usedFallback)
    {
        return new ResolvedRoute
        {
            Mode = ShimMode.Bind,
            // Keep both indices even if a family has no address: binding to the interface still
            // makes connections of that family fail instead of leaking through a VPN's default route.
            IfIndexV4 = adapter.IfIndexV4 > 0 ? adapter.IfIndexV4 : adapter.PrimaryIfIndex,
            IfIndexV6 = adapter.IfIndexV6 > 0 ? adapter.IfIndexV6 : adapter.PrimaryIfIndex,
            HasV4 = adapter.HasIPv4,
            HasV6 = adapter.HasIPv6,
            AdapterId = adapter.Id,
            AdapterName = adapter.Name,
            UsedFallback = usedFallback,
            Reason = usedFallback ? $"Резервная сеть «{adapter.Name}»" : $"Через «{adapter.Name}»",
        };
    }
}
