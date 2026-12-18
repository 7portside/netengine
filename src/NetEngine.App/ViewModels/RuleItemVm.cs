using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Media;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;

namespace NetEngine.App.ViewModels;

public sealed class AttachmentItemVm
{
    public string ProcessName { get; init; } = string.Empty;
    public string PidText { get; init; } = string.Empty;
    public string ModeText { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public string SocketsText { get; init; } = string.Empty;
    public Brush ModeBrush { get; init; } = UiTheme.Accent;
    public Brush ModeBg { get; init; } = UiTheme.AccentSoft;
    public Brush ModeBorder { get; init; } = UiTheme.AccentBorder;
}

/// <summary>View model for one routing rule: combines persisted rule data with live runtime state.</summary>
public sealed class RuleItemVm : ObservableObject
{
    private string _attachmentsSignature = string.Empty;

    public AppRule Rule { get; private set; } = new();
    public Guid Id => Rule.Id;

    public string Name { get; private set; } = string.Empty;
    public string ProcessNamesText { get; private set; } = string.Empty;
    public string ExecutablePath { get; private set; } = string.Empty;
    public bool HasExePath { get; private set; }
    public bool IsEnabled { get; private set; }
    public bool IsAdapterTarget { get; private set; }
    public bool ShowBypassVpn { get; private set; }
    public bool BypassVpn { get; private set; }
    public string TargetSummary { get; private set; } = string.Empty;
    public string TargetDetail { get; private set; } = string.Empty;
    public string TargetGlyph { get; private set; } = "\uE774";
    public Brush TargetIconBrush { get; private set; } = UiTheme.Accent;
    public Brush TargetIconBg { get; private set; } = UiTheme.AccentSoft;

    public string RouteStatusText { get; private set; } = string.Empty;
    public Brush RouteStatusBrush { get; private set; } = UiTheme.Muted;
    public Brush RouteStatusBg { get; private set; } = UiTheme.MutedSoft;
    public Brush RouteStatusBorder { get; private set; } = UiTheme.MutedBorder;

    public string PolicySummary { get; private set; } = string.Empty;
    public bool HasPolicySummary { get; private set; }

    public ObservableCollection<AttachmentItemVm> Attachments { get; } = new();
    public bool HasAttachments { get; private set; }
    public string AttachmentSummary { get; private set; } = string.Empty;
    public bool HasFailures { get; private set; }
    public string FailureText { get; private set; } = string.Empty;
    public bool AccessDeniedFailure { get; private set; }
    public bool IsConflicting { get; private set; }
    public string ConflictText { get; private set; } = string.Empty;
    public bool CanLaunch { get; private set; }
    public bool CanAttach => true;
    public string LaunchTooltip { get; private set; } = string.Empty;

    public void Apply(
        AppRule rule,
        RuntimeSnapshot snapshot,
        IReadOnlyList<AdapterInfo> adapters,
        bool vpnActive,
        IReadOnlyList<string> conflicts,
        bool engineRunning)
    {
        Rule = rule;
        Name = string.IsNullOrWhiteSpace(rule.Name) ? "Без названия" : rule.Name;
        ProcessNamesText = rule.ProcessNames.Count > 0
            ? string.Join("  ·  ", rule.ProcessNames)
            : string.IsNullOrWhiteSpace(rule.ExecutablePath) ? "процессы не указаны" : System.IO.Path.GetFileName(rule.ExecutablePath);
        ExecutablePath = rule.ExecutablePath;
        HasExePath = !string.IsNullOrWhiteSpace(rule.ExecutablePath) && System.IO.File.Exists(rule.ExecutablePath);
        IsEnabled = rule.Enabled;
        IsAdapterTarget = rule.TargetKind == RouteTargetKind.Adapter;
        BypassVpn = rule.BypassVpn && IsAdapterTarget;
        ShowBypassVpn = BypassVpn;

        var adapter = IsAdapterTarget ? RouteResolver.FindAdapter(adapters, rule.AdapterId) : null;
        switch (rule.TargetKind)
        {
            case RouteTargetKind.System:
                TargetSummary = "Системный маршрут";
                TargetDetail = "Как настроено в Windows — может использовать VPN";
                TargetGlyph = "\uE774";
                TargetIconBrush = UiTheme.Accent;
                TargetIconBg = UiTheme.AccentSoft;
                break;

            case RouteTargetKind.Block:
                TargetSummary = "Блокировать трафик";
                TargetDetail = "Разрешены только локальные подключения";
                TargetGlyph = "\uE72E";
                TargetIconBrush = UiTheme.Red;
                TargetIconBg = UiTheme.RedSoft;
                break;

            default:
                if (adapter is not null)
                {
                    TargetSummary = adapter.Name;
                    var address = adapter.HasIPv4 ? adapter.PrimaryIPv4 : adapter.HasIPv6 ? adapter.PrimaryIPv6 : "без IP-адреса";
                    TargetDetail = $"{AdapterClassifier.KindLabel(adapter.Kind, adapter.IsVpn)} · {address}" + (adapter.IsVpn ? " · VPN" : string.Empty) + (adapter.IsActive ? string.Empty : " · не в сети");
                    TargetGlyph = AdapterItemVm.KindGlyphFor(adapter.Kind);
                    TargetIconBrush = adapter.IsVpn ? UiTheme.Violet : adapter.IsActive ? UiTheme.Accent : UiTheme.Muted;
                    TargetIconBg = adapter.IsVpn ? UiTheme.VioletSoft : adapter.IsActive ? UiTheme.AccentSoft : UiTheme.MutedSoft;
                }
                else
                {
                    TargetSummary = string.IsNullOrWhiteSpace(rule.AdapterNameHint) ? "Сеть не найдена" : rule.AdapterNameHint;
                    TargetDetail = "Сеть не найдена — измените правило";
                    TargetGlyph = "\uE7BA";
                    TargetIconBrush = UiTheme.Red;
                    TargetIconBg = UiTheme.RedSoft;
                }

                break;
        }

        var res = RouteResolver.Resolve(rule, adapters, vpnActive);
        if (!rule.Enabled)
        {
            RouteStatusText = "Правило отключено";
            RouteStatusBrush = UiTheme.Muted;
            RouteStatusBg = UiTheme.MutedSoft;
            RouteStatusBorder = UiTheme.MutedBorder;
        }
        else if (rule.TargetKind == RouteTargetKind.System)
        {
            RouteStatusText = "Системный маршрут";
            RouteStatusBrush = UiTheme.Accent;
            RouteStatusBg = UiTheme.AccentSoft;
            RouteStatusBorder = UiTheme.AccentBorder;
        }
        else if (rule.TargetKind == RouteTargetKind.Block)
        {
            RouteStatusText = "Блокировка";
            RouteStatusBrush = UiTheme.Red;
            RouteStatusBg = UiTheme.RedSoft;
            RouteStatusBorder = UiTheme.RedBorder;
        }
        else if (res.Mode == ShimMode.Bind && !res.UsedFallback)
        {
            RouteStatusText = "Маршрут активен";
            RouteStatusBrush = UiTheme.Green;
            RouteStatusBg = UiTheme.GreenSoft;
            RouteStatusBorder = UiTheme.GreenBorder;
        }
        else if (res.Mode == ShimMode.Bind && res.UsedFallback)
        {
            RouteStatusText = $"Резерв: {res.AdapterName}";
            RouteStatusBrush = UiTheme.Amber;
            RouteStatusBg = UiTheme.AmberSoft;
            RouteStatusBorder = UiTheme.AmberBorder;
        }
        else if (res.Mode == ShimMode.System)
        {
            RouteStatusText = res.UsedFallback ? "Резерв: системный маршрут" : "Системный маршрут";
            RouteStatusBrush = res.UsedFallback ? UiTheme.Amber : UiTheme.Accent;
            RouteStatusBg = res.UsedFallback ? UiTheme.AmberSoft : UiTheme.AccentSoft;
            RouteStatusBorder = res.UsedFallback ? UiTheme.AmberBorder : UiTheme.AccentBorder;
        }
        else if (res.BlockedByVpnBypass)
        {
            RouteStatusText = "Остановлено: обход VPN";
            RouteStatusBrush = UiTheme.Amber;
            RouteStatusBg = UiTheme.AmberSoft;
            RouteStatusBorder = UiTheme.AmberBorder;
        }
        else
        {
            RouteStatusText = "Остановлено: сеть недоступна";
            RouteStatusBrush = UiTheme.Red;
            RouteStatusBg = UiTheme.RedSoft;
            RouteStatusBorder = UiTheme.RedBorder;
        }

        // Human-readable policy summary for the card footer.
        if (rule.TargetKind == RouteTargetKind.Adapter)
        {
            var fallback = rule.Fallback switch
            {
                FallbackMode.Block => "резерв: блокировка",
                FallbackMode.System => rule.BypassVpn ? "резерв: система (не VPN)" : "резерв: системный маршрут",
                FallbackMode.Adapter => $"резерв: {RuleAdapterName(adapters, rule.FallbackAdapterId, rule.FallbackAdapterNameHint)}",
                _ => string.Empty,
            };
            var strict = rule.FailClosed ? "строгий режим" : "мягкий режим";
            PolicySummary = $"{fallback} · {strict}";
            HasPolicySummary = true;
        }
        else
        {
            PolicySummary = string.Empty;
            HasPolicySummary = false;
        }

        IsConflicting = conflicts.Count > 0;
        ConflictText = conflicts.Count > 0 ? "Конфликт: " + string.Join("; ", conflicts) : string.Empty;

        var ruleAttachments = snapshot.Attachments.Where(a => a.RuleId == rule.Id).ToList();
        var failures = snapshot.Failures.Where(f => f.RuleId == rule.Id).ToList();
        HasAttachments = ruleAttachments.Count > 0;
        var bound = ruleAttachments.Sum(a => a.SocketsBound);
        var blocked = ruleAttachments.Sum(a => a.SocketsBlocked);
        if (HasAttachments)
        {
            AttachmentSummary = $"{ruleAttachments.Count} проц. · {bound} соед. направлено" + (blocked > 0 ? $" · {blocked} заблокировано" : string.Empty);
        }
        else
        {
            AttachmentSummary = engineRunning && rule.Enabled ? "Процессы не запущены" : string.Empty;
        }

        HasFailures = failures.Count > 0;
        AccessDeniedFailure = failures.Any(f => f.AccessDenied);
        if (HasFailures)
        {
            var first = failures[0];
            FailureText = $"{first.ProcessName} (PID {first.Pid}): {first.Error}" + (failures.Count > 1 ? $" · ещё {failures.Count - 1}" : string.Empty);
        }
        else
        {
            FailureText = string.Empty;
        }

        CanLaunch = engineRunning && rule.Enabled && HasExePath;
        LaunchTooltip = !rule.Enabled ? "Правило отключено" : !engineRunning ? "Сначала запустите движок" : !HasExePath ? "В правиле не указан существующий exe-файл" : $"Запустить «{System.IO.Path.GetFileName(rule.ExecutablePath)}» сразу через это правило";

        var attachmentSignature = string.Join("|", ruleAttachments.Select(a => $"{a.Pid}:{a.Mode}:{a.AdapterName}:{a.SocketsBound}:{a.SocketsBlocked}:{a.Reason}"));
        if (attachmentSignature != _attachmentsSignature)
        {
            _attachmentsSignature = attachmentSignature;
            Attachments.Clear();
            foreach (var a in ruleAttachments)
            {
                var (text, brush, bg, border) = a.Mode switch
                {
                    ShimMode.Bind => ($"напрямую · {a.AdapterName}", UiTheme.Green, UiTheme.GreenSoft, UiTheme.GreenBorder),
                    ShimMode.Block => ("заблокировано", UiTheme.Red, UiTheme.RedSoft, UiTheme.RedBorder),
                    _ => ("системный маршрут", UiTheme.Accent, UiTheme.AccentSoft, UiTheme.AccentBorder),
                };
                Attachments.Add(new AttachmentItemVm
                {
                    ProcessName = a.ProcessName,
                    PidText = $"PID {a.Pid}",
                    ModeText = text,
                    Reason = a.Reason,
                    SocketsText = a.SocketsBound > 0 || a.SocketsBlocked > 0
                        ? $"{a.SocketsBound} соед." + (a.SocketsBlocked > 0 ? $" · {a.SocketsBlocked} блок." : string.Empty)
                        : string.Empty,
                    ModeBrush = brush,
                    ModeBg = bg,
                    ModeBorder = border,
                });
            }
        }

        OnPropertyChanged(string.Empty);
    }

    private static string RuleAdapterName(IReadOnlyList<AdapterInfo> adapters, string id, string hint)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return "не выбрана";
        }

        var a = RouteResolver.FindAdapter(adapters, id);
        return a?.Name ?? (string.IsNullOrWhiteSpace(hint) ? "не найдена" : hint);
    }
}
