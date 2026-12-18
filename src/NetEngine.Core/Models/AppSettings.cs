namespace NetEngine.Core.Models;

/// <summary>
/// Application settings, persisted to settings.json.
/// </summary>
public sealed class AppSettings
{
    // ---- Startup / window ----
    public bool StartEngineOnLaunch { get; set; } = true;
    public bool StartMinimizedToTray { get; set; }
    public bool MinimizeToTrayOnClose { get; set; } = true;
    public bool AutoStartWithWindows { get; set; }
    public bool ShowInactiveAdapters { get; set; }

    // ---- Scanning ----
    public int ProcessScanIntervalMs { get; set; } = 750;
    public int NetworkScanIntervalMs { get; set; } = 2000;
    public int ProbeIntervalSeconds { get; set; } = 15;
    public int ProbeTimeoutMs { get; set; } = 1500;
    public bool RequireInternetProbe { get; set; } = true;
    public List<string> ProbeTargetsV4 { get; set; } = new() { "1.1.1.1:443", "8.8.8.8:443", "223.5.5.5:443" };
    public List<string> ProbeTargetsV6 { get; set; } = new() { "[2606:4700:4700::1111]:443", "[2001:4860:4860::8888]:443" };

    // ---- Routing ----
    /// <summary>Keep loopback, link-local and private LAN destinations on the system route.</summary>
    public bool SkipLocalDestinations { get; set; } = true;
    public bool DefaultFailClosed { get; set; } = true;

    /// <summary>Optional catch-all route for every user process that does not match an explicit rule.</summary>
    public DefaultRouteSettings DefaultRoute { get; set; } = new();

    // ---- VPN detection ----
    /// <summary>Case-insensitive substrings matched against adapter name and description.</summary>
    public List<string> VpnPatterns { get; set; } = new()
    {
        "wintun", "wireguard", "openvpn", "tap-windows", "tap adapter", "warp",
        "tailscale", "zerotier", "nordlynx", "proton", "mullvad", "windscribe",
        "surfshark", "expressvpn", "anyconnect", "globalprotect", "fortinet",
        "softether", "vpn", "tunnel", "l2tp", "pptp", "sstp", "ikev2", "ppp",
    };

    public AppSettings Clone() => new()
    {
        StartEngineOnLaunch = StartEngineOnLaunch,
        StartMinimizedToTray = StartMinimizedToTray,
        MinimizeToTrayOnClose = MinimizeToTrayOnClose,
        AutoStartWithWindows = AutoStartWithWindows,
        ShowInactiveAdapters = ShowInactiveAdapters,
        ProcessScanIntervalMs = ProcessScanIntervalMs,
        NetworkScanIntervalMs = NetworkScanIntervalMs,
        ProbeIntervalSeconds = ProbeIntervalSeconds,
        ProbeTimeoutMs = ProbeTimeoutMs,
        RequireInternetProbe = RequireInternetProbe,
        ProbeTargetsV4 = new List<string>(ProbeTargetsV4),
        ProbeTargetsV6 = new List<string>(ProbeTargetsV6),
        SkipLocalDestinations = SkipLocalDestinations,
        DefaultFailClosed = DefaultFailClosed,
        DefaultRoute = (DefaultRoute ?? new DefaultRouteSettings()).Clone(),
        VpnPatterns = new List<string>(VpnPatterns),
    };

    /// <summary>Clamps numeric values that could make the engine unusable if edited by hand.</summary>
    public void Normalize()
    {
        ProcessScanIntervalMs = Math.Clamp(ProcessScanIntervalMs, 250, 10_000);
        NetworkScanIntervalMs = Math.Clamp(NetworkScanIntervalMs, 500, 30_000);
        ProbeIntervalSeconds = Math.Clamp(ProbeIntervalSeconds, 5, 600);
        ProbeTimeoutMs = Math.Clamp(ProbeTimeoutMs, 250, 10_000);
        ProbeTargetsV4 = CleanList(ProbeTargetsV4);
        ProbeTargetsV6 = CleanList(ProbeTargetsV6);
        VpnPatterns = CleanList(VpnPatterns);
        DefaultRoute ??= new DefaultRouteSettings();
        DefaultRoute.Normalize();
        if (ProbeTargetsV4.Count == 0)
        {
            ProbeTargetsV4.Add("1.1.1.1:443");
        }
    }

    private static List<string> CleanList(IEnumerable<string>? source)
    {
        if (source is null)
        {
            return new List<string>();
        }

        return source
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
