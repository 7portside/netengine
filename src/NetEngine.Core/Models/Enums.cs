namespace NetEngine.Core.Models;

/// <summary>How an adapter is classified for display and routing defaults.</summary>
public enum AdapterKind
{
    Other,
    WiFi,
    Ethernet,
    UsbTether,
    Vpn,
    Virtual,
    Loopback,
}

/// <summary>Where an application's traffic should go.</summary>
public enum RouteTargetKind
{
    /// <summary>Bind sockets to a concrete network adapter.</summary>
    Adapter,
    /// <summary>Use the normal system route (could be a VPN).</summary>
    System,
    /// <summary>Do not let the application reach non-local destinations.</summary>
    Block,
}

/// <summary>What to do when the primary adapter of a rule is unavailable.</summary>
public enum FallbackMode
{
    /// <summary>Block non-local traffic (fail closed).</summary>
    Block,
    /// <summary>Use the normal system route (could be a VPN).</summary>
    System,
    /// <summary>Use another adapter chosen by the user.</summary>
    Adapter,
}

/// <summary>Mode written into the shared memory block read by the injected shim.</summary>
public enum ShimMode
{
    System = 0,
    Bind = 1,
    Block = 2,
}

public enum ProbeStatus
{
    Disabled = 0,
    Unknown = 1,
    Ok = 2,
    Failed = 3,
}

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
}

public enum EngineRunState
{
    Stopped,
    Running,
}

/// <summary>Built-in one-click rule templates.</summary>
public enum RulePreset
{
    Steam,
    Torrents,
}
