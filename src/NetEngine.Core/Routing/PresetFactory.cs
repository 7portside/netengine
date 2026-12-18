using NetEngine.Core.Models;

namespace NetEngine.Core.Routing;

/// <summary>Built-in rule templates for the two most common scenarios: Steam and torrent clients.</summary>
public static class PresetFactory
{
    // Steam downloads and content connections are handled by the main steam.exe process.
    // CEF helpers (steamwebhelper.exe) are sandboxed children and are intentionally not in the
    // default preset; users can add steamwebhelper.exe to the rule manually if they want store traffic routed too.
    public static readonly string[] SteamProcesses =
    {
        "steam.exe",
    };

    public static readonly string[] TorrentProcesses =
    {
        "qbittorrent.exe", "utorrent.exe", "bittorrent.exe", "transmission-qt.exe",
        "transmission-daemon.exe", "transmission.exe", "deluge.exe", "deluged.exe",
        "tixati.exe", "bitcomet.exe", "vuze.exe", "aria2c.exe",
    };

    public static AppRule Create(RulePreset preset, IReadOnlyList<AdapterInfo> adapters, AppSettings? settings = null)
    {
        var adapter = PickPreferredAdapter(adapters);
        var failClosed = settings?.DefaultFailClosed ?? true;
        return preset switch
        {
            RulePreset.Steam => new AppRule
            {
                Name = "Steam",
                ProcessNames = SteamProcesses.ToList(),
                TargetKind = adapter is not null ? RouteTargetKind.Adapter : RouteTargetKind.System,
                AdapterId = adapter?.Id ?? string.Empty,
                AdapterNameHint = adapter?.Name ?? string.Empty,
                BypassVpn = false,
                Fallback = adapter is not null ? FallbackMode.System : FallbackMode.Block,
                FailClosed = failClosed,
                AutoAttach = true,
                PresetId = "steam",
            },
            RulePreset.Torrents => new AppRule
            {
                Name = "Торренты",
                ProcessNames = TorrentProcesses.ToList(),
                TargetKind = adapter is not null ? RouteTargetKind.Adapter : RouteTargetKind.System,
                AdapterId = adapter?.Id ?? string.Empty,
                AdapterNameHint = adapter?.Name ?? string.Empty,
                BypassVpn = true,
                Fallback = FallbackMode.Block,
                FailClosed = true,
                AutoAttach = true,
                PresetId = "torrents",
            },
            _ => new AppRule(),
        };
    }

    /// <summary>
    /// Preset default: the current system-default physical adapter when possible, otherwise the
    /// first usable non-VPN adapter (Wi-Fi, Ethernet, USB tether — whichever works). The user
    /// can always pick any other network, including a VPN adapter, in the rule editor.
    /// </summary>
    public static AdapterInfo? PickPreferredAdapter(IReadOnlyList<AdapterInfo> adapters)
    {
        var candidates = adapters
            .Where(a => !a.IsVpn && a.IsEligible && a.IsActive && a.PrimaryIfIndex > 0)
            .OrderByDescending(a => a.IsAvailable)
            .ThenByDescending(a => a.IsSystemDefault)
            .ThenBy(a => a.Kind switch
            {
                AdapterKind.WiFi => 0,
                AdapterKind.Ethernet => 1,
                AdapterKind.UsbTether => 2,
                _ => 3,
            })
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        return candidates.FirstOrDefault();
    }
}
