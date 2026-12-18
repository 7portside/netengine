using System.Text.Json.Serialization;

namespace NetEngine.Core.Models;

/// <summary>
/// Catch-all egress policy: every process of the current user that does not match an explicit
/// rule is attached to the selected adapter. System services, protected processes and Windows
/// shell helpers cannot be injected and stay on the system route.
/// </summary>
public sealed class DefaultRouteSettings
{
    public const string DefaultRuleName = "Остальные приложения";

    /// <summary>Identifier used only for resolution/logging; never persisted in rules.json.</summary>
    public static readonly Guid DefaultRuleId = Guid.Parse("0f0f0f0f-0f0f-4f0f-8f0f-0f0f0f0f0f01");

    public bool Enabled { get; set; }

    public string AdapterId { get; set; } = string.Empty;
    public string AdapterNameHint { get; set; } = string.Empty;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FallbackMode Fallback { get; set; } = FallbackMode.System;

    public string FallbackAdapterId { get; set; } = string.Empty;
    public string FallbackAdapterNameHint { get; set; } = string.Empty;

    /// <summary>Block sockets if binding to the selected adapter fails instead of using the system route.</summary>
    public bool FailClosed { get; set; } = true;

    public DefaultRouteSettings Clone() => new()
    {
        Enabled = Enabled,
        AdapterId = AdapterId,
        AdapterNameHint = AdapterNameHint,
        Fallback = Fallback,
        FallbackAdapterId = FallbackAdapterId,
        FallbackAdapterNameHint = FallbackAdapterNameHint,
        FailClosed = FailClosed,
    };

    public void Normalize()
    {
        AdapterId = (AdapterId ?? string.Empty).Trim();
        AdapterNameHint = (AdapterNameHint ?? string.Empty).Trim();
        FallbackAdapterId = (FallbackAdapterId ?? string.Empty).Trim();
        FallbackAdapterNameHint = (FallbackAdapterNameHint ?? string.Empty).Trim();

        if (string.IsNullOrWhiteSpace(AdapterId))
        {
            // No target network: the feature cannot be enabled safely.
            Enabled = false;
            AdapterNameHint = string.Empty;
        }

        if (Fallback != FallbackMode.Adapter)
        {
            FallbackAdapterId = string.Empty;
            FallbackAdapterNameHint = string.Empty;
        }
        else if (string.IsNullOrWhiteSpace(FallbackAdapterId))
        {
            Fallback = FallbackMode.System;
            FallbackAdapterNameHint = string.Empty;
        }
    }

    /// <summary>Builds a normal <see cref="AppRule"/> so the same RouteResolver logic drives the catch-all route.</summary>
    public AppRule ToRule()
    {
        var copy = Clone();
        copy.Normalize();
        return new AppRule
        {
            Id = DefaultRuleId,
            Name = DefaultRuleName,
            Enabled = copy.Enabled,
            TargetKind = RouteTargetKind.Adapter,
            AdapterId = copy.AdapterId,
            AdapterNameHint = copy.AdapterNameHint,
            BypassVpn = false,
            Fallback = copy.Fallback,
            FallbackAdapterId = copy.FallbackAdapterId,
            FallbackAdapterNameHint = copy.FallbackAdapterNameHint,
            FailClosed = copy.FailClosed,
            AutoAttach = true,
        };
    }
}
