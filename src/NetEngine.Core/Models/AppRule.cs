using System.Text.Json.Serialization;

namespace NetEngine.Core.Models;

/// <summary>
/// A user-defined routing rule. Rules are stored in rules.json and can be edited by hand.
/// </summary>
public sealed class AppRule
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional main executable (used for launching and for the file picker).</summary>
    public string ExecutablePath { get; set; } = string.Empty;

    /// <summary>
    /// Process executable names such as "steam.exe" or "steamwebhelper.exe".
    /// Wildcards * and ? are supported. Matching is case-insensitive.
    /// </summary>
    public List<string> ProcessNames { get; set; } = new();

    public bool Enabled { get; set; } = true;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public RouteTargetKind TargetKind { get; set; } = RouteTargetKind.Adapter;

    /// <summary>Stable adapter id (NetworkInterface.Id GUID) used when TargetKind is Adapter.</summary>
    public string AdapterId { get; set; } = string.Empty;

    /// <summary>Last known adapter name. Only a hint for UI when the adapter is missing.</summary>
    public string AdapterNameHint { get; set; } = string.Empty;

    /// <summary>
    /// VPN bypass: traffic goes directly through the chosen adapter, and if the adapter is gone
    /// it will never silently fall back into an active VPN (the fallback becomes Block).
    /// </summary>
    public bool BypassVpn { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public FallbackMode Fallback { get; set; } = FallbackMode.System;

    public string FallbackAdapterId { get; set; } = string.Empty;
    public string FallbackAdapterNameHint { get; set; } = string.Empty;

    /// <summary>
    /// If the shim cannot bind a socket to the selected adapter, refuse non-local traffic
    /// instead of letting it take the system route.
    /// </summary>
    public bool FailClosed { get; set; } = true;

    /// <summary>Attach to matching processes automatically while the engine is running.</summary>
    public bool AutoAttach { get; set; } = true;

    public string LaunchArguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;

    public string? PresetId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    public AppRule Clone() => new()
    {
        Id = Id,
        Name = Name,
        ExecutablePath = ExecutablePath,
        ProcessNames = new List<string>(ProcessNames),
        Enabled = Enabled,
        TargetKind = TargetKind,
        AdapterId = AdapterId,
        AdapterNameHint = AdapterNameHint,
        BypassVpn = BypassVpn,
        Fallback = Fallback,
        FallbackAdapterId = FallbackAdapterId,
        FallbackAdapterNameHint = FallbackAdapterNameHint,
        FailClosed = FailClosed,
        AutoAttach = AutoAttach,
        LaunchArguments = LaunchArguments,
        WorkingDirectory = WorkingDirectory,
        PresetId = PresetId,
        CreatedAt = CreatedAt,
    };

    /// <summary>Returns a normalized copy (trimmed names, lower-case process names, deduplicated).</summary>
    public AppRule Normalize()
    {
        Name = Name.Trim();
        ExecutablePath = ExecutablePath.Trim();
        AdapterId = AdapterId.Trim();
        AdapterNameHint = AdapterNameHint.Trim();
        FallbackAdapterId = FallbackAdapterId.Trim();
        FallbackAdapterNameHint = FallbackAdapterNameHint.Trim();
        LaunchArguments = LaunchArguments.Trim();
        WorkingDirectory = WorkingDirectory.Trim();

        var names = new List<string>();
        foreach (var raw in ProcessNames)
        {
            foreach (var part in raw.Split(new[] { ';', ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var name = part.ToLowerInvariant();
                if (name.Length == 0)
                {
                    continue;
                }

                if (!Path.HasExtension(name) && !name.Contains('*') && !name.Contains('?'))
                {
                    name += ".exe";
                }

                if (!names.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    names.Add(name);
                }
            }
        }

        ProcessNames = names;

        if (ProcessNames.Count == 0 && !string.IsNullOrWhiteSpace(ExecutablePath))
        {
            var fileName = Path.GetFileName(ExecutablePath).ToLowerInvariant();
            if (fileName.Length > 0)
            {
                ProcessNames.Add(fileName);
            }
        }

        if (TargetKind != RouteTargetKind.Adapter)
        {
            AdapterId = string.Empty;
            AdapterNameHint = string.Empty;
            BypassVpn = false;
            Fallback = FallbackMode.Block;
            FallbackAdapterId = string.Empty;
            FallbackAdapterNameHint = string.Empty;
        }

        if (Fallback != FallbackMode.Adapter)
        {
            FallbackAdapterId = string.Empty;
            FallbackAdapterNameHint = string.Empty;
        }

        return this;
    }

    /// <summary>Basic validation. Returns a list of human readable errors (empty when valid).</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(Name))
        {
            errors.Add("Укажите название правила.");
        }

        if (ProcessNames.Count == 0 && string.IsNullOrWhiteSpace(ExecutablePath))
        {
            errors.Add("Укажите имя процесса или путь к exe-файлу.");
        }

        if (ProcessNames.Any(n => n.Trim() == "*" || n.Trim() == "*.*"))
        {
            errors.Add("Шаблон «*» для всех процессов запрещён: выберите конкретные процессы.");
        }

        if (TargetKind == RouteTargetKind.Adapter && string.IsNullOrWhiteSpace(AdapterId))
        {
            errors.Add("Выберите сеть для маршрутизации.");
        }

        if (Fallback == FallbackMode.Adapter && string.IsNullOrWhiteSpace(FallbackAdapterId))
        {
            errors.Add("Выберите резервную сеть или измените резервный режим.");
        }

        if (!string.IsNullOrWhiteSpace(ExecutablePath))
        {
            if (ExecutablePath.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                errors.Add("Путь к exe-файлу содержит недопустимые символы.");
            }
        }

        return errors;
    }

    public string ProcessNamesDisplay => string.Join(", ", ProcessNames);
}
