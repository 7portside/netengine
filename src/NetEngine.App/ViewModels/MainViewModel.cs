using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using NetEngine.App.Services;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;
using NetEngine.Core.Services;

namespace NetEngine.App.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly AppHost _host;
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _toastTimer;
    private RuntimeSnapshot _snapshot = new();
    private bool _engineRunning;
    private bool _isEngineBusy;
    private Dictionary<Guid, List<string>> _conflictMap = new();

    public MainViewModel(AppHost host)
    {
        _host = host;
        _dispatcher = Dispatcher.CurrentDispatcher;

        ActiveAdaptersView = new ListCollectionView(Adapters) { Filter = o => o is AdapterItemVm { IsActive: true } };
        InactiveAdaptersView = new ListCollectionView(Adapters) { Filter = o => o is AdapterItemVm { IsActive: false } };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastVisible = false;
        };
    }

    public ObservableCollection<AdapterItemVm> Adapters { get; } = new();
    public ListCollectionView ActiveAdaptersView { get; }
    public ListCollectionView InactiveAdaptersView { get; }
    public ObservableCollection<RuleItemVm> Rules { get; } = new();
    public ObservableCollection<LogEntryVm> Logs { get; } = new();
    public ObservableCollection<LogEntryVm> VisibleLogs { get; } = new();

    public AppSettings Settings => _host.Settings;
    public IReadOnlyList<AdapterInfo> CurrentAdapters => _host.Network.Adapters;
    public string Version => _host.Version;
    public string DataDirectory => _host.Paths.DataDirectory;
    public bool NativeRuntimeAvailable => _host.Injector.IsAvailable;
    public string NativeRuntimeStatus => NativeRuntimeAvailable
        ? $"Нативные компоненты готовы ({_host.Injector.NativeRoot})"
        : $"Нативные компоненты не найдены — выполните scripts\\build.ps1 ({_host.Injector.NativeRoot})";

    // ---------------- Engine state ----------------
    public bool EngineRunning => _engineRunning;
    public bool IsEngineBusy => _isEngineBusy;
    public bool CanToggleEngine => !_isEngineBusy;
    public bool IsElevated => _host.IsElevated;
    public bool ShowAdminButton => !IsElevated;
    public string EngineToggleText => _engineRunning ? "Остановить движок" : "Запустить движок";
    public string EngineGlyph => _engineRunning ? "\uE769" : "\uE768";
    public Brush EngineButtonBackground => _engineRunning ? UiTheme.Surface3 : UiTheme.Accent;
    public Brush EngineButtonForeground => _engineRunning ? UiTheme.Text : UiTheme.Make("#051320");
    public Brush EngineButtonBorder => _engineRunning ? UiTheme.MutedBorder : UiTheme.Accent;
    public string EngineStatusTitle => _engineRunning ? "Движок работает" : "Движок остановлен";
    public string EngineStatusDetail
    {
        get
        {
            var enabled = Rules.Count(r => r.IsEnabled);
            return _engineRunning
                ? $"{enabled} правил · {AttachmentCount} процессов"
                : "Маршрутизация выключена";
        }
    }

    public Brush EngineStatusBrush => _engineRunning ? UiTheme.Green : UiTheme.Muted;
    public Brush EngineStatusBg => _engineRunning ? UiTheme.GreenSoft : UiTheme.MutedSoft;
    public Brush EngineStatusBorder => _engineRunning ? UiTheme.GreenBorder : UiTheme.MutedBorder;

    // ---------------- Networks ----------------
    public bool VpnActive { get; private set; }
    public bool HasVpn => VpnActive;
    public string VpnBannerText { get; private set; } = string.Empty;
    public int ActiveAdapterCount => Adapters.Count(a => a.IsActive);
    public int InactiveAdapterCount => Adapters.Count(a => !a.IsActive);
    public bool HasActiveAdapters => ActiveAdapterCount > 0;
    public bool NoActiveAdapters => !HasActiveAdapters;
    public string TotalSpeedText { get; private set; } = "↓ 0   ↑ 0 Мбит/с";
    public string NetworkSummaryText { get; private set; } = "Поиск сетей…";
    public string LastScanText { get; private set; } = string.Empty;

    // ---------------- Rules ----------------
    public bool HasRules => Rules.Count > 0;
    public bool NoRules => !HasRules;
    public int RuleCount => Rules.Count;
    public int EnabledRuleCount => Rules.Count(r => r.IsEnabled);
    public int ConflictsCount { get; private set; }
    public bool HasConflicts => ConflictsCount > 0;
    public string ConflictBannerText { get; private set; } = string.Empty;

    // ---------------- Runtime counts ----------------
    public int AttachmentCount { get; private set; }
    public int FailureCount { get; private set; }
    public long TotalSockets { get; private set; }
    public string ActiveRoutesSummary => Rules.Count == 0
        ? "Правил пока нет"
        : $"{Rules.Count(r => r.Attachments.Count > 0)} из {RuleCount} правил активно";

    // ---------------- Catch-all default route ----------------
    public bool DefaultRouteEnabled { get; private set; }
    public string DefaultRouteSummary { get; private set; } = "Все приложения без правил используют системный маршрут Windows.";
    public string DefaultRouteDetail { get; private set; } = string.Empty;
    public int DefaultAttachmentCount { get; private set; }
    public long DefaultSockets { get; private set; }
    public Brush DefaultRouteBrush { get; private set; } = UiTheme.TextSecondary;
    public Brush DefaultRouteBg { get; private set; } = UiTheme.MutedSoft;
    public Brush DefaultRouteBorder { get; private set; } = UiTheme.MutedBorder;

    // ---------------- Toast ----------------
    private string _toastText = string.Empty;
    private bool _toastVisible;
    private bool _toastIsError;
    public string ToastText { get => _toastText; private set => SetProperty(ref _toastText, value); }
    public bool ToastVisible { get => _toastVisible; private set => SetProperty(ref _toastVisible, value); }
    public Brush ToastBackground => _toastIsError ? UiTheme.RedSoft : UiTheme.AccentSoft;
    public Brush ToastBorder => _toastIsError ? UiTheme.RedBorder : UiTheme.AccentBorder;
    public Brush ToastForeground => _toastIsError ? UiTheme.Red : UiTheme.Text;

    // ---------------- Logs ----------------
    private int _logFilterIndex;
    public int LogFilterIndex
    {
        get => _logFilterIndex;
        set
        {
            if (SetProperty(ref _logFilterIndex, value))
            {
                RebuildVisibleLogs();
            }
        }
    }

    public void Initialize()
    {
        _host.Log.EntryAdded += OnLogAdded;
        _host.Network.AdaptersUpdated += OnAdaptersUpdated;
        _host.Engine.StateChanged += OnEngineStateChanged;
        _host.Engine.RuntimeUpdated += OnRuntimeUpdated;
        _host.Rules.Changed += OnRulesChanged;

        _engineRunning = _host.Engine.IsRunning;
        ApplyAdapters(_host.Network.Adapters);
        ReloadRules();
        foreach (var entry in _host.Log.Recent)
        {
            AddLogEntry(entry);
        }

        if (string.IsNullOrWhiteSpace(ToastText) && _host.Settings.StartEngineOnLaunch)
        {
            // Nothing to announce; the engine state is visible in the sidebar.
        }

        RaiseDerived();
    }

    public void StartEngineInBackgroundIfNeeded()
    {
        if (_host.Settings.StartEngineOnLaunch && !_host.Engine.IsRunning)
        {
            _ = StartEngineAsync();
        }
    }

    public async Task ToggleEngineAsync()
    {
        if (_isEngineBusy)
        {
            return;
        }

        if (_host.Engine.IsRunning)
        {
            await StopEngineAsync();
        }
        else
        {
            await StartEngineAsync();
        }
    }

    public async Task StartEngineAsync()
    {
        if (_isEngineBusy || _host.Engine.IsRunning)
        {
            return;
        }

        _isEngineBusy = true;
        RaiseDerived();
        try
        {
            await Task.Run(() => _host.Engine.Start());
        }
        catch (Exception ex)
        {
            _host.Log.Error("engine", $"Не удалось запустить движок: {ex.Message}", ex);
            ShowToast("Не удалось запустить движок: " + ex.Message, isError: true);
        }
        finally
        {
            _isEngineBusy = false;
            _engineRunning = _host.Engine.IsRunning;
            RefreshRulesLive();
            RaiseDerived();
        }
    }

    public async Task StopEngineAsync()
    {
        if (_isEngineBusy || !_host.Engine.IsRunning)
        {
            return;
        }

        _isEngineBusy = true;
        RaiseDerived();
        try
        {
            await Task.Run(() => _host.Engine.Stop());
        }
        catch (Exception ex)
        {
            _host.Log.Error("engine", $"Не удалось остановить движок: {ex.Message}", ex);
            ShowToast("Не удалось остановить движок: " + ex.Message, isError: true);
        }
        finally
        {
            _isEngineBusy = false;
            _engineRunning = _host.Engine.IsRunning;
            RefreshRulesLive();
            RaiseDerived();
        }
    }

    public void RelaunchElevated()
    {
        if (_host.IsElevated)
        {
            return;
        }

        if (_host.RestartElevated(out var error))
        {
            RequestExit?.Invoke();
        }
        else
        {
            ShowToast(error, isError: true);
        }
    }

    public event Action? RequestExit;

    // ---------------- Event handlers ----------------
    private void OnLogAdded(LogEntry entry)
    {
        if (_dispatcher.CheckAccess())
        {
            AddLogEntry(entry);
        }
        else
        {
            _dispatcher.BeginInvoke(new Action(() => AddLogEntry(entry)));
        }
    }

    private void AddLogEntry(LogEntry entry)
    {
        var vm = new LogEntryVm(entry);
        Logs.Add(vm);
        while (Logs.Count > 1000)
        {
            Logs.RemoveAt(0);
        }

        if (MatchesFilter(entry.Level, LogFilterIndex))
        {
            VisibleLogs.Add(vm);
            while (VisibleLogs.Count > 1000)
            {
                VisibleLogs.RemoveAt(0);
            }
        }
    }

    private static bool MatchesFilter(LogLevel level, int filterIndex) => filterIndex switch
    {
        1 => level == LogLevel.Info,
        2 => level >= LogLevel.Warning,
        3 => level == LogLevel.Error,
        4 => level == LogLevel.Debug,
        _ => true,
    };

    private void RebuildVisibleLogs()
    {
        VisibleLogs.Clear();
        foreach (var entry in Logs.Where(l => MatchesFilter(l.Level, LogFilterIndex)))
        {
            VisibleLogs.Add(entry);
        }
    }

    public void ClearLogView()
    {
        Logs.Clear();
        VisibleLogs.Clear();
    }

    private void OnAdaptersUpdated(IReadOnlyList<AdapterInfo> adapters)
    {
        if (_dispatcher.CheckAccess())
        {
            ApplyAdapters(adapters);
        }
        else
        {
            _dispatcher.BeginInvoke(new Action(() => ApplyAdapters(adapters)));
        }
    }

    private void ApplyAdapters(IReadOnlyList<AdapterInfo> infos)
    {
        var byId = infos.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        for (var i = Adapters.Count - 1; i >= 0; i--)
        {
            if (!byId.ContainsKey(Adapters[i].Id))
            {
                Adapters.RemoveAt(i);
            }
        }

        foreach (var info in infos)
        {
            var existing = Adapters.FirstOrDefault(a => string.Equals(a.Id, info.Id, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                existing.Update(info);
            }
            else
            {
                Adapters.Add(new AdapterItemVm(info));
            }
        }

        ActiveAdaptersView.Refresh();
        InactiveAdaptersView.Refresh();

        VpnActive = RouteResolver.IsVpnActive(infos);
        var vpns = infos.Where(a => a.IsVpn && a.IsActive).Select(a => $"«{a.Name}»").ToList();
        VpnBannerText = VpnActive
            ? $"Обнаружен VPN: {string.Join(", ", vpns)}. Приложения с включённым обходом VPN выходят напрямую через выбранную сеть, остальной трафик остаётся в VPN. Если у VPN включён kill switch, он может блокировать такой обход."
            : string.Empty;

        var totalRx = Adapters.Where(a => a.IsActive).Sum(a => a.RxMbps);
        var totalTx = Adapters.Where(a => a.IsActive).Sum(a => a.TxMbps);
        TotalSpeedText = $"↓ {AdapterItemVm.FormatMbps(totalRx)}   ↑ {AdapterItemVm.FormatMbps(totalTx)} Мбит/с";
        NetworkSummaryText = ActiveAdapterCount == 0
            ? "Активные сети не найдены — подключите Wi-Fi, Ethernet или USB-модем"
            : $"{ActiveAdapterCount} активн. · {InactiveAdapterCount} неактивн.";
        LastScanText = $"Обновлено {DateTime.Now:HH:mm:ss}";

        RefreshRulesLive();
        RaiseDerived();
    }

    private void OnRulesChanged()
    {
        if (_dispatcher.CheckAccess())
        {
            ReloadRules();
        }
        else
        {
            _dispatcher.BeginInvoke(new Action(ReloadRules));
        }
    }

    private void ReloadRules()
    {
        var rules = _host.Rules.Rules;
        var existing = Rules.ToDictionary(r => r.Id);
        var newOrder = new List<RuleItemVm>(rules.Count);
        foreach (var rule in rules)
        {
            if (existing.TryGetValue(rule.Id, out var vm))
            {
                existing.Remove(rule.Id);
                newOrder.Add(vm);
            }
            else
            {
                newOrder.Add(new RuleItemVm());
            }
        }

        Rules.Clear();
        foreach (var vm in newOrder)
        {
            Rules.Add(vm);
        }

        RecomputeConflicts();
        RefreshRulesLive();
        RaiseDerived();
    }

    private void RecomputeConflicts()
    {
        var rules = _host.Rules.Rules;
        var conflicts = ProcessMatcher.FindConflicts(rules);
        var map = new Dictionary<Guid, List<string>>();
        foreach (var rule in rules)
        {
            map[rule.Id] = new List<string>();
        }

        foreach (var conflict in conflicts)
        {
            map[conflict.First.Id].Add($"с «{conflict.Second.Name}» по {conflict.Pattern}");
            map[conflict.Second.Id].Add($"с «{conflict.First.Name}» по {conflict.Pattern} (приоритет у «{conflict.First.Name}»)");
        }

        _conflictMap = map;
        ConflictsCount = conflicts.Count;
        ConflictBannerText = conflicts.Count == 0
            ? string.Empty
            : $"Пересекаются правила: {string.Join("; ", conflicts.Take(3).Select(c => $"«{c.First.Name}» и «{c.Second.Name}» ({c.Pattern})"))}{(conflicts.Count > 3 ? "…" : string.Empty)}. Для процесса сработает правило, расположенное выше в списке.";
    }

    private void OnEngineStateChanged(EngineRunState state)
    {
        if (_dispatcher.CheckAccess())
        {
            ApplyEngineState(state);
        }
        else
        {
            _dispatcher.BeginInvoke(new Action(() => ApplyEngineState(state)));
        }
    }

    private void ApplyEngineState(EngineRunState state)
    {
        _engineRunning = state == EngineRunState.Running;
        if (!_engineRunning)
        {
            _snapshot = new RuntimeSnapshot();
        }

        RefreshRulesLive();
        RaiseDerived();
    }

    private void OnRuntimeUpdated(RuntimeSnapshot snapshot)
    {
        if (_dispatcher.CheckAccess())
        {
            _snapshot = snapshot;
            RefreshRulesLive();
            RaiseDerived();
        }
        else
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                _snapshot = snapshot;
                RefreshRulesLive();
                RaiseDerived();
            }));
        }
    }

    private void RefreshRulesLive()
    {
        var rules = _host.Rules.Rules;
        if (Rules.Count != rules.Count)
        {
            ReloadRules();
            return;
        }

        var adapters = _host.Network.Adapters;
        var vpnActive = RouteResolver.IsVpnActive(adapters);
        for (var i = 0; i < Rules.Count; i++)
        {
            var vm = Rules[i];
            var rule = rules.FirstOrDefault(r => r.Id == vm.Id) ?? rules[i];
            IReadOnlyList<string> conflicts = _conflictMap.TryGetValue(rule.Id, out var list) ? list : Array.Empty<string>();
            vm.Apply(rule, _snapshot, adapters, vpnActive, conflicts, _engineRunning);
        }
    }

    private void UpdateDefaultRouteSummary()
    {
        var route = _host.Settings.DefaultRoute ?? new DefaultRouteSettings();
        var adapters = _host.Network.Adapters;
        var attachments = _snapshot.Attachments.Where(a => a.IsDefaultRoute).ToList();
        DefaultRouteEnabled = route.Enabled;
        DefaultAttachmentCount = attachments.Count;
        DefaultSockets = attachments.Sum(a => a.SocketsBound);

        if (!route.Enabled)
        {
            DefaultRouteSummary = "Все приложения без явного правила используют системный маршрут Windows.";
            DefaultRouteDetail = "Явные правила работают как обычно. Функцию можно включить в Настройках.";
            DefaultRouteBrush = UiTheme.TextSecondary;
            DefaultRouteBg = UiTheme.MutedSoft;
            DefaultRouteBorder = UiTheme.MutedBorder;
            return;
        }

        var targetAdapter = RouteResolver.FindAdapter(adapters, route.AdapterId);
        var targetName = targetAdapter?.Name
                         ?? (string.IsNullOrWhiteSpace(route.AdapterNameHint) ? "сеть не выбрана" : route.AdapterNameHint);
        var detail = DefaultAttachmentCount > 0
            ? $"Подключено процессов: {DefaultAttachmentCount} · направлено соединений: {DefaultSockets}"
            : "Подходящие процессы будут подключаться автоматически";
        if (!_engineRunning)
        {
            detail = "Движок остановлен — подключение новых процессов не выполняется.";
        }

        if (string.IsNullOrWhiteSpace(route.AdapterId))
        {
            DefaultRouteSummary = "Сеть для остальных приложений не выбрана";
            DefaultRouteDetail = detail;
            DefaultRouteBrush = UiTheme.Amber;
            DefaultRouteBg = UiTheme.AmberSoft;
            DefaultRouteBorder = UiTheme.AmberBorder;
            return;
        }

        var rule = route.ToRule();
        var res = RouteResolver.Resolve(rule, adapters, RouteResolver.IsVpnActive(adapters));
        DefaultRouteDetail = detail;

        if (res.Mode == ShimMode.Bind && !res.UsedFallback)
        {
            DefaultRouteSummary = $"Остальные приложения → {res.AdapterName}";
            DefaultRouteBrush = UiTheme.Green;
            DefaultRouteBg = UiTheme.GreenSoft;
            DefaultRouteBorder = UiTheme.GreenBorder;
        }
        else if (res.Mode == ShimMode.Bind)
        {
            DefaultRouteSummary = $"Остальные приложения → резервная сеть «{res.AdapterName}»";
            DefaultRouteBrush = UiTheme.Amber;
            DefaultRouteBg = UiTheme.AmberSoft;
            DefaultRouteBorder = UiTheme.AmberBorder;
        }
        else if (res.Mode == ShimMode.System)
        {
            DefaultRouteSummary = $"Остальные приложения → системный маршрут (резерв; «{targetName}» недоступна)";
            DefaultRouteBrush = UiTheme.Amber;
            DefaultRouteBg = UiTheme.AmberSoft;
            DefaultRouteBorder = UiTheme.AmberBorder;
        }
        else
        {
            DefaultRouteSummary = $"Остальные приложения остановлены: «{targetName}» недоступна";
            DefaultRouteBrush = UiTheme.Amber;
            DefaultRouteBg = UiTheme.AmberSoft;
            DefaultRouteBorder = UiTheme.AmberBorder;
        }
    }

    private void RaiseDerived()
    {
        AttachmentCount = _snapshot.Attachments.Count;
        FailureCount = _snapshot.Failures.Count;
        TotalSockets = _snapshot.Attachments.Sum(a => a.SocketsBound);
        UpdateDefaultRouteSummary();

        foreach (var name in new[]
                 {
                     nameof(EngineRunning), nameof(IsEngineBusy), nameof(CanToggleEngine), nameof(EngineToggleText), nameof(EngineGlyph),
                     nameof(EngineButtonBackground), nameof(EngineButtonForeground), nameof(EngineButtonBorder),
                     nameof(EngineStatusTitle), nameof(EngineStatusDetail), nameof(EngineStatusBrush), nameof(EngineStatusBg), nameof(EngineStatusBorder),
                     nameof(IsElevated), nameof(ShowAdminButton), nameof(VpnActive), nameof(HasVpn), nameof(VpnBannerText),
                     nameof(ActiveAdapterCount), nameof(InactiveAdapterCount), nameof(HasActiveAdapters), nameof(NoActiveAdapters),
                     nameof(TotalSpeedText), nameof(NetworkSummaryText), nameof(LastScanText),
                     nameof(HasRules), nameof(NoRules), nameof(RuleCount), nameof(EnabledRuleCount), nameof(ConflictsCount), nameof(HasConflicts), nameof(ConflictBannerText),
                     nameof(AttachmentCount), nameof(FailureCount), nameof(TotalSockets), nameof(ActiveRoutesSummary),
                     nameof(DefaultRouteEnabled), nameof(DefaultRouteSummary), nameof(DefaultRouteDetail),
                     nameof(DefaultAttachmentCount), nameof(DefaultSockets),
                     nameof(DefaultRouteBrush), nameof(DefaultRouteBg), nameof(DefaultRouteBorder),
                     nameof(CanRelaunch), nameof(Settings), nameof(NativeRuntimeAvailable), nameof(NativeRuntimeStatus),
                 })
        {
            OnPropertyChanged(name);
        }
    }

    public bool CanRelaunch => !IsElevated;

    // ---------------- Rule actions ----------------
    public AppRule CreatePreset(RulePreset preset) => PresetFactory.Create(preset, _host.Network.Adapters, _host.Settings);

    public void SaveRule(AppRule rule, bool isNew)
    {
        if (isNew)
        {
            _host.Rules.Add(rule);
            ShowToast($"Правило «{rule.Name}» добавлено.");
        }
        else
        {
            _host.Rules.Update(rule);
            ShowToast($"Правило «{rule.Name}» сохранено.");
        }
    }

    public void SetRuleEnabled(RuleItemVm item, bool enabled)
    {
        var rule = item.Rule.Clone();
        rule.Enabled = enabled;
        try
        {
            _host.Rules.Update(rule);
        }
        catch (Exception ex)
        {
            _host.Log.Error("rules", $"Не удалось изменить правило: {ex.Message}", ex);
            ShowToast("Не удалось изменить правило: " + ex.Message, isError: true);
        }
    }

    public void MoveRule(RuleItemVm item, int delta)
    {
        _host.Rules.Move(item.Id, delta);
    }

    public void DeleteRule(RuleItemVm item)
    {
        if (_host.Rules.Remove(item.Id))
        {
            ShowToast($"Правило «{item.Name}» удалено.");
        }
    }

    public async Task LaunchRuleAsync(RuleItemVm item)
    {
        if (!_engineRunning)
        {
            ShowToast("Сначала запустите движок, затем запускайте приложение.");
            return;
        }

        if (!item.HasExePath)
        {
            ShowToast("В правиле не указан существующий exe-файл. Измените правило, чтобы запускать приложение из NetEngine.", isError: true);
            return;
        }

        try
        {
            var pid = await Task.Run(() => _host.Engine.Launch(item.Id));
            ShowToast($"Запущено: {item.Name} (PID {pid}) через «{item.TargetSummary}».");
        }
        catch (Exception ex)
        {
            _host.Log.Error("engine", $"Не удалось запустить «{item.Name}»: {ex.Message}");
            ShowToast("Не удалось запустить: " + ex.Message, isError: true);
        }
    }

    public async Task AttachRuleNowAsync(RuleItemVm item)
    {
        if (!_engineRunning)
        {
            ShowToast("Сначала запустите движок.");
            return;
        }

        try
        {
            var (attached, failed) = await Task.Run(() => _host.Engine.AttachNow(item.Id));
            if (attached == 0 && failed == 0)
            {
                ShowToast($"Процессы правила «{item.Name}» сейчас не запущены.");
            }
            else
            {
                ShowToast($"«{item.Name}»: подключено процессов — {attached}" + (failed > 0 ? $", не удалось — {failed} (подробности в журнале и на карточке правила)." : "."), failed > 0 && attached == 0);
            }
        }
        catch (Exception ex)
        {
            ShowToast("Не удалось подключиться: " + ex.Message, isError: true);
        }
    }

    // ---------------- Settings / logs / misc ----------------
    public void SaveSettings(AppSettings draft)
    {
        try
        {
            _host.SaveSettings(draft);
            ShowToast("Настройки сохранены.");
            RefreshRulesLive();
            RaiseDerived();
        }
        catch (Exception ex)
        {
            _host.Log.Error("settings", $"Не удалось сохранить настройки: {ex.Message}", ex);
            ShowToast("Не удалось сохранить настройки: " + ex.Message, isError: true);
        }
    }

    public void RefreshNetworks()
    {
        try
        {
            _host.Network.Refresh();
        }
        catch (Exception ex)
        {
            _host.Log.Warn("net", $"Не удалось обновить список сетей: {ex.Message}");
        }
    }

    public void OpenDataFolder() => OpenInExplorer(_host.Paths.DataDirectory);
    public void OpenLogsFolder() => OpenInExplorer(_host.Paths.LogDirectory);

    public string CreateDiagnosticsReport()
    {
        var path = DiagnosticsService.CreateReport(_host.Paths, _host.Network.Adapters, _host.Version);
        _host.Log.Info("diagnostics", $"Диагностика сохранена: {path}");
        return path;
    }

    public void OpenInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{path}\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowToast("Не удалось открыть папку: " + ex.Message, isError: true);
        }
    }

    public string ExportRulesToFile(string path)
    {
        var rules = _host.Rules.Rules;
        var json = JsonSerializer.Serialize(rules, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
        File.WriteAllText(path, json, new System.Text.UTF8Encoding(false));
        _host.Log.Info("rules", $"Экспортировано правил: {rules.Count} → {path}");
        return path;
    }

    public int ImportRulesFromFile(string path)
    {
        var json = File.ReadAllText(path);
        var imported = JsonSerializer.Deserialize<List<AppRule>>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        }) ?? new List<AppRule>();

        var valid = imported.Where(r => r is not null && r.Validate().Count == 0).ToList();
        var skipped = imported.Count - valid.Count;

        if (valid.Count == 0)
        {
            ShowToast("В файле не найдено корректных правил.", isError: true);
            return 0;
        }

        // Imported rules get new ids so they can be merged with existing ones without collisions.
        foreach (var rule in valid)
        {
            rule.Id = Guid.NewGuid();
        }

        var existing = _host.Rules.Rules.ToList();
        existing.AddRange(valid);
        _host.Rules.ReplaceAll(existing);
        ShowToast($"Импортировано правил: {valid.Count}" + (skipped > 0 ? $", пропущено: {skipped}." : "."));
        return valid.Count;
    }

    public void ShowToast(string text, bool isError = false)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(() => ShowToast(text, isError)));
            return;
        }

        _toastIsError = isError;
        ToastText = text;
        ToastVisible = true;
        _toastTimer.Stop();
        _toastTimer.Start();
        OnPropertyChanged(nameof(ToastBackground));
        OnPropertyChanged(nameof(ToastBorder));
        OnPropertyChanged(nameof(ToastForeground));
    }

    public void Shutdown()
    {
        _host.Log.EntryAdded -= OnLogAdded;
        _host.Network.AdaptersUpdated -= OnAdaptersUpdated;
        _host.Engine.StateChanged -= OnEngineStateChanged;
        _host.Engine.RuntimeUpdated -= OnRuntimeUpdated;
        _host.Rules.Changed -= OnRulesChanged;
    }
}
