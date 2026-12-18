namespace NetEngine.Core.Models;

/// <summary>Process information collected from Toolhelp32 + QueryFullProcessImageName.</summary>
public sealed record ProcessInfo
{
    public required int Pid { get; init; }
    public int ParentPid { get; init; }
    public required string Name { get; init; }
    public string Path { get; init; } = string.Empty;
    public bool PathAccessible { get; init; }
    public long CreationTimeFileTime { get; init; }
}

/// <summary>Result of resolving a rule against the current network state.</summary>
public sealed record ResolvedRoute
{
    public ShimMode Mode { get; init; } = ShimMode.System;
    public int IfIndexV4 { get; init; }
    public int IfIndexV6 { get; init; }
    public bool HasV4 { get; init; }
    public bool HasV6 { get; init; }
    public string AdapterId { get; init; } = string.Empty;
    public string AdapterName { get; init; } = string.Empty;
    public bool UsedFallback { get; init; }
    public bool BlockedByVpnBypass { get; init; }
    public string Reason { get; init; } = string.Empty;

    /// <summary>Changes whenever anything that affects the shim needs to be rewritten.</summary>
    public string Signature => $"{Mode}|{IfIndexV4}|{IfIndexV6}|{HasV6}|{AdapterId}";
}

/// <summary>Runtime view of one injected process.</summary>
public sealed record AttachmentInfo
{
    public required int Pid { get; init; }
    public required string ProcessName { get; init; }
    public Guid? RuleId { get; init; }
    public string RuleName { get; init; } = string.Empty;
    public ShimMode Mode { get; init; }
    public string AdapterName { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public long SocketsBound { get; init; }
    public long SocketsBlocked { get; init; }
    public bool UsedFallback { get; init; }
    public bool BypassVpn { get; init; }

    /// <summary>True when this process was attached by the catch-all "all other apps" route, not by a user rule.</summary>
    public bool IsDefaultRoute { get; init; }
}

/// <summary>An injection attempt that failed (shown in the UI and log).</summary>
public sealed record InjectionFailure
{
    public required int Pid { get; init; }
    public required string ProcessName { get; init; }
    public Guid RuleId { get; init; }
    public string RuleName { get; init; } = string.Empty;
    public string Error { get; init; } = string.Empty;
    public bool AccessDenied { get; init; }
    public DateTimeOffset TimeUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Immutable runtime state published by the engine to the UI.</summary>
public sealed record RuntimeSnapshot
{
    public IReadOnlyList<AttachmentInfo> Attachments { get; init; } = Array.Empty<AttachmentInfo>();
    public IReadOnlyList<InjectionFailure> Failures { get; init; } = Array.Empty<InjectionFailure>();
    public DateTimeOffset UpdatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Log record shown in the UI and written to disk.</summary>
public sealed record LogEntry
{
    public DateTimeOffset Time { get; init; } = DateTimeOffset.Now;
    public LogLevel Level { get; init; } = LogLevel.Info;
    public string Source { get; init; } = "app";
    public string Message { get; init; } = string.Empty;
    public string? Exception { get; init; }

    public string LevelLabel => Level switch
    {
        LogLevel.Debug => "DEBUG",
        LogLevel.Info => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        _ => "INFO",
    };
}

/// <summary>Internal probe result stored per adapter.</summary>
public sealed record ProbeRecord
{
    public ProbeStatus V4 { get; init; } = ProbeStatus.Unknown;
    public ProbeStatus V6 { get; init; } = ProbeStatus.Unknown;
    public string ErrorV4 { get; init; } = string.Empty;
    public string ErrorV6 { get; init; } = string.Empty;
    public DateTimeOffset? CheckedAtUtc { get; init; }
}
