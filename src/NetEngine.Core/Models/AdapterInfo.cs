namespace NetEngine.Core.Models;

/// <summary>
/// Immutable snapshot of a network adapter discovered on this machine.
/// </summary>
public sealed record AdapterInfo
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public AdapterKind Kind { get; init; }
    public bool IsVpn { get; init; }
    public bool IsUp { get; init; }
    public bool IsOperational { get; init; }
    public bool HasGateway { get; init; }
    public IReadOnlyList<string> IPv4Addresses { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> IPv6Addresses { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Gateways { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> DnsServers { get; init; } = Array.Empty<string>();
    public int IfIndexV4 { get; init; }
    public int IfIndexV6 { get; init; }
    public string MacAddress { get; init; } = string.Empty;
    public long LinkSpeedBps { get; init; }
    public long RxBytes { get; init; }
    public long TxBytes { get; init; }
    public double RxMbps { get; init; }
    public double TxMbps { get; init; }
    public bool IsSystemDefault { get; init; }
    public ProbeStatus ProbeV4 { get; init; } = ProbeStatus.Disabled;
    public ProbeStatus ProbeV6 { get; init; } = ProbeStatus.Disabled;
    public string ProbeErrorV4 { get; init; } = string.Empty;
    public string ProbeErrorV6 { get; init; } = string.Empty;
    public DateTimeOffset? LastProbeUtc { get; init; }
    /// <summary>True when the adapter has enough configuration to be a routing target.</summary>
    public bool IsEligible { get; init; }
    /// <summary>True when the adapter is expected to carry internet traffic right now.</summary>
    public bool IsAvailable { get; init; }
    /// <summary>True when the adapter is worth showing on the dashboard.</summary>
    public bool IsActive { get; init; }
    /// <summary>Human readable reason for the current state (used on the Networks page).</summary>
    public string StatusReason { get; init; } = string.Empty;

    public bool HasIPv4 => IPv4Addresses.Count > 0;
    public bool HasIPv6 => IPv6Addresses.Count > 0;
    public string PrimaryIPv4 => IPv4Addresses.Count > 0 ? IPv4Addresses[0] : string.Empty;
    public string PrimaryIPv6 => IPv6Addresses.Count > 0 ? IPv6Addresses[0] : string.Empty;
    public string PrimaryGateway => Gateways.Count > 0 ? Gateways[0] : string.Empty;
    public int PrimaryIfIndex => IfIndexV4 > 0 ? IfIndexV4 : IfIndexV6;
}
