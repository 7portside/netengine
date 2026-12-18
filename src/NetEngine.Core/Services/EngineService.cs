using NetEngine.Core.Interop;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;

namespace NetEngine.Core.Services;

/// <summary>
/// The routing engine: watches processes, attaches the native shim to matching apps and keeps each
/// injected process's shared routing config in sync with adapter health and rule changes.
/// </summary>
public sealed class EngineService : IDisposable
{
    private sealed class Attachment
    {
        public int Pid { get; init; }
        public long CreationTime { get; init; }
        public string ProcessName { get; init; } = string.Empty;
        public string ProcessPath { get; init; } = string.Empty;
        public Guid? RuleId { get; set; }
        public string RuleName { get; set; } = string.Empty;
        public ShimChannel Channel { get; init; } = null!;
        public ResolvedRoute Route { get; set; } = new();
        public ShimMode Mode { get; set; }
        public string AdapterName { get; set; } = string.Empty;
        public string Reason { get; set; } = string.Empty;
        public bool UsedFallback { get; set; }
        public bool BypassVpn { get; set; }
        public bool SkipLocal { get; set; }
        public bool FailClosed { get; set; }
        public string AppliedSignature { get; set; } = string.Empty;
        public long SocketsBound { get; set; }
        public long SocketsBlocked { get; set; }
        public bool IsDefaultRoute { get; set; }
    }

    private sealed class FailureRecord
    {
        public long CreationTime { get; init; }
        public Guid RuleId { get; init; }
        public string RuleName { get; init; } = string.Empty;
        public string ProcessName { get; init; } = string.Empty;
        public string Error { get; init; } = string.Empty;
        public bool AccessDenied { get; init; }
        public bool IsDefaultRoute { get; init; }
        public DateTimeOffset NextRetryUtc { get; init; }
        public DateTimeOffset TimeUtc { get; init; }
    }

    private readonly LogService _log;
    private readonly RuleStore _rules;
    private readonly NetworkMonitorService _network;
    private readonly ShimInjector _injector;
    private readonly ProcessMonitor _processMonitor;
    private readonly Func<IReadOnlyList<AdapterInfo>> _getAdapters;
    private readonly Func<int, bool> _isCurrentUser;
    private readonly object _gate = new();
    private readonly Dictionary<int, Attachment> _attachments = new();
    private readonly Dictionary<int, FailureRecord> _failures = new();
    private AppSettings _settings;
    private Timer? _processTimer;
    private Timer? _statsTimer;
    private bool _disposed;

    public bool IsRunning { get; private set; }
    public bool IsNativeRuntimeAvailable => _injector.IsAvailable;

    public event Action<EngineRunState>? StateChanged;
    public event Action<RuntimeSnapshot>? RuntimeUpdated;

    public EngineService(
        LogService log,
        RuleStore rules,
        NetworkMonitorService network,
        ShimInjector injector,
        AppSettings settings,
        ProcessMonitor? processMonitor = null,
        Func<IReadOnlyList<AdapterInfo>>? adaptersProvider = null,
        Func<int, bool>? currentUserCheck = null)
    {
        _log = log;
        _rules = rules;
        _network = network;
        _injector = injector;
        _settings = settings.Clone();
        _processMonitor = processMonitor ?? new ProcessMonitor();
        _getAdapters = adaptersProvider ?? (() => _network.Adapters);
        _isCurrentUser = currentUserCheck ?? ProcessOwnership.IsCurrentUser;

        _rules.Changed += OnRulesChanged;
        _network.AdaptersUpdated += OnAdaptersUpdated;
    }

    public IReadOnlyList<AttachmentInfo> CurrentAttachments
    {
        get
        {
            lock (_gate)
            {
                return BuildSnapshotLocked().Attachments;
            }
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (IsRunning)
            {
                return;
            }

            if (!_injector.IsAvailable)
            {
                throw new InvalidOperationException(
                    $"Нативные компоненты не найдены в «{_injector.NativeRoot}». Соберите проект: scripts\\build.ps1 — или скачайте готовый релиз.");
            }

            IsRunning = true;
            _processTimer = new Timer(_ => OnProcessTimer(), null, 0, _settings.ProcessScanIntervalMs);
            _statsTimer = new Timer(_ => OnStatsTimer(), null, 1000, 1000);
            _log.Info("engine", "Движок запущен.");

            try
            {
                TickLocked();
            }
            catch (Exception ex)
            {
                _log.Error("engine", $"Ошибка первого прохода движка: {ex.Message}", ex);
            }

            StateChanged?.Invoke(EngineRunState.Running);
            PublishRuntimeLocked();
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            if (!IsRunning)
            {
                return;
            }

            StopLocked("Движок остановлен.");
        }
    }

    private void StopLocked(string logMessage)
    {
        IsRunning = false;
        _processTimer?.Dispose();
        _processTimer = null;
        _statsTimer?.Dispose();
        _statsTimer = null;

        foreach (var att in _attachments.Values)
        {
            try
            {
                att.Channel.Write(active: false, ShimMode.System, null, skipLocal: true, failClosed: true, bypassVpn: false, ruleName: string.Empty);
            }
            catch (Exception ex)
            {
                _log.Debug("engine", $"Не удалось сбросить маршрут PID {att.Pid}: {ex.Message}");
            }

            att.Channel.Dispose();
        }

        _attachments.Clear();
        _failures.Clear();
        _log.Info("engine", logMessage);
        StateChanged?.Invoke(EngineRunState.Stopped);
        PublishRuntimeLocked();
    }

    public void UpdateSettings(AppSettings settings)
    {
        lock (_gate)
        {
            var previousDefault = _settings.DefaultRoute.Clone();
            _settings = settings.Clone();
            if (_disposed)
            {
                return;
            }

            // If the catch-all policy changed, let previously failed background injections retry at once.
            if (!DefaultRouteEquals(previousDefault, _settings.DefaultRoute))
            {
                foreach (var pid in _failures.Where(kv => kv.Value.IsDefaultRoute).Select(kv => kv.Key).ToList())
                {
                    _failures.Remove(pid);
                }
            }

            if (IsRunning)
            {
                _processTimer?.Change(0, _settings.ProcessScanIntervalMs);
            }

            if (IsRunning)
            {
                TickLocked();
                PublishRuntimeLocked();
            }
        }
    }

    /// <summary>
    /// Starts a rule's executable suspended, injects the shim before its first instruction and resumes it.
    /// Returns the new process id. Blocks while the injector runs, so call it from a worker thread.
    /// </summary>
    public int Launch(Guid ruleId)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!IsRunning)
            {
                throw new InvalidOperationException("Движок остановлен. Сначала запустите движок, затем запускайте приложение.");
            }

            var rule = _rules.Get(ruleId) ?? throw new InvalidOperationException("Правило не найдено.");
            if (!rule.Enabled)
            {
                throw new InvalidOperationException("Правило отключено. Включите его перед запуском приложения.");
            }

            if (string.IsNullOrWhiteSpace(rule.ExecutablePath))
            {
                throw new InvalidOperationException("В правиле не указан путь к exe-файлу. Измените правило, чтобы запускать приложение из NetEngine.");
            }

            var exe = rule.ExecutablePath;
            if (!File.Exists(exe))
            {
                throw new FileNotFoundException($"Файл «{exe}» не найден.", exe);
            }

            var adapters = _getAdapters();
            var resolution = RouteResolver.Resolve(rule, adapters, RouteResolver.IsVpnActive(adapters));
            var process = ProcessLauncher.StartSuspended(exe, rule.LaunchArguments, string.IsNullOrWhiteSpace(rule.WorkingDirectory) ? null : rule.WorkingDirectory);
            var resumed = false;
            ShimChannel? channel = null;
            Attachment? added = null;
            try
            {
                var mapName = $"NetEngine.Shim.v1.{process.Pid}";
                if (_attachments.Remove(process.Pid, out var stale))
                {
                    SafeDispose(stale);
                }

                channel = ShimChannel.CreateOrOpen(mapName);
                channel.Write(true, resolution.Mode, resolution, _settings.SkipLocalDestinations, rule.FailClosed, rule.BypassVpn, rule.Name);

                var result = _injector.Inject(process.Pid, exe, mapName);
                if (!result.Success)
                {
                    throw new InvalidOperationException($"Не удалось внедрить маршрутизацию в «{Path.GetFileName(exe)}»: {result.Error}");
                }

                var att = new Attachment
                {
                    Pid = process.Pid,
                    CreationTime = process.CreationTimeFileTime,
                    ProcessName = Path.GetFileName(exe),
                    ProcessPath = exe,
                    RuleId = rule.Id,
                    RuleName = rule.Name,
                    Channel = channel,
                    Route = resolution,
                    Mode = resolution.Mode,
                    AdapterName = resolution.AdapterName,
                    Reason = resolution.Reason,
                    UsedFallback = resolution.UsedFallback,
                    BypassVpn = rule.BypassVpn,
                    SkipLocal = _settings.SkipLocalDestinations,
                    FailClosed = rule.FailClosed,
                    AppliedSignature = resolution.Signature,
                };

                _attachments[process.Pid] = att;
                added = att;
                _failures.Remove(process.Pid);
                channel = null; // owned by the attachment now
                process.Resume();
                resumed = true;
                _log.Info("engine", $"Запущено: {att.ProcessName} (PID {process.Pid}) по правилу «{rule.Name}» — {resolution.Reason}.");
                return process.Pid;
            }
            finally
            {
                if (!resumed)
                {
                    process.Terminate();
                    if (added is not null)
                    {
                        _attachments.Remove(process.Pid);
                        added.Channel.Dispose();
                    }
                }

                if (channel is not null)
                {
                    channel.Dispose();
                }

                process.Dispose();
                if (resumed)
                {
                    PublishRuntimeLocked();
                }
            }
        }
    }

    /// <summary>Attaches the shim to all currently running processes that match the rule, regardless of AutoAttach.</summary>
    public (int Attached, int Failed) AttachNow(Guid ruleId)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!IsRunning)
            {
                throw new InvalidOperationException("Движок остановлен. Сначала запустите движок.");
            }

            var rule = _rules.Get(ruleId) ?? throw new InvalidOperationException("Правило не найдено.");
            if (!rule.Enabled)
            {
                throw new InvalidOperationException("Правило отключено.");
            }

            var adapters = _getAdapters();
            var resolution = RouteResolver.Resolve(rule, adapters, RouteResolver.IsVpnActive(adapters));
            var processes = _processMonitor.Scan();
            var attached = 0;
            var failed = 0;
            var now = DateTimeOffset.UtcNow;

            foreach (var proc in processes)
            {
                if (ShouldSkip(proc) || !ProcessMatcher.Matches(rule, proc))
                {
                    continue;
                }

                if (_attachments.TryGetValue(proc.Pid, out var existing) && existing.CreationTime == proc.CreationTimeFileTime)
                {
                    var ruleChanged = existing.RuleId != rule.Id;
                    ApplyRouteLocked(existing, rule, resolution, announceRuleChange: ruleChanged);
                    attached++;
                    continue;
                }

                _failures.Remove(proc.Pid);
                if (TryAttachLocked(proc, rule, resolution, now))
                {
                    attached++;
                }
                else
                {
                    failed++;
                }
            }

            PublishRuntimeLocked();
            return (attached, failed);
        }
    }

    private void OnProcessTimer()
    {
        if (_disposed || !IsRunning)
        {
            return;
        }

        if (Monitor.TryEnter(_gate))
        {
            try
            {
                if (!_disposed && IsRunning)
                {
                    TickLocked();
                }
            }
            catch (Exception ex)
            {
                _log.Error("engine", $"Ошибка прохода движка: {ex.Message}", ex);
            }
            finally
            {
                Monitor.Exit(_gate);
            }
        }
    }

    private void OnStatsTimer()
    {
        if (_disposed || !IsRunning)
        {
            return;
        }

        if (Monitor.TryEnter(_gate))
        {
            try
            {
                if (!_disposed && IsRunning && RefreshCountersLocked())
                {
                    PublishRuntimeLocked();
                }
            }
            catch (Exception ex)
            {
                _log.Debug("engine", $"Ошибка чтения счётчиков shim: {ex.Message}");
            }
            finally
            {
                Monitor.Exit(_gate);
            }
        }
    }

    private bool RefreshCountersLocked()
    {
        var changed = false;
        foreach (var att in _attachments.Values)
        {
            try
            {
                att.Channel.TouchHeartbeat();
                var (bound, blocked) = att.Channel.ReadCounters();
                if (bound != att.SocketsBound || blocked != att.SocketsBlocked)
                {
                    att.SocketsBound = bound;
                    att.SocketsBlocked = blocked;
                    changed = true;
                }
            }
            catch
            {
                // Process might be exiting; the next tick removes it.
            }
        }

        return changed;
    }

    private void OnRulesChanged()
    {
        if (!IsRunning || _disposed || !Monitor.TryEnter(_gate))
        {
            return;
        }

        try
        {
            if (!_disposed && IsRunning)
            {
                TickLocked();
            }
        }
        catch (Exception ex)
        {
            _log.Error("engine", $"Ошибка применения правил: {ex.Message}", ex);
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    private void OnAdaptersUpdated(IReadOnlyList<AdapterInfo> adapters)
    {
        if (!IsRunning || _disposed || !Monitor.TryEnter(_gate))
        {
            return;
        }

        try
        {
            if (!_disposed && IsRunning)
            {
                TickLocked();
            }
        }
        catch (Exception ex)
        {
            _log.Error("engine", $"Ошибка применения состояния сетей: {ex.Message}", ex);
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    private void TickLocked()
    {
        if (!IsRunning)
        {
            return;
        }

        var rules = _rules.Rules;
        var adapters = _getAdapters();
        var vpnActive = RouteResolver.IsVpnActive(adapters);
        var now = DateTimeOffset.UtcNow;
        var processes = _processMonitor.Scan();
        var byPid = new Dictionary<int, ProcessInfo>(processes.Count);
        foreach (var p in processes)
        {
            byPid[p.Pid] = p;
        }

        var changed = false;

        // Remove attachments whose process exited (also guards against PID reuse via creation time).
        foreach (var att in _attachments.Values.ToList())
        {
            if (!byPid.TryGetValue(att.Pid, out var proc) || proc.CreationTimeFileTime != att.CreationTime)
            {
                _attachments.Remove(att.Pid);
                SafeDispose(att);
                _log.Debug("engine", $"{att.ProcessName} (PID {att.Pid}) завершён — маршрутизация снята.");
                changed = true;
            }
        }

        foreach (var pid in _failures.Keys.ToList())
        {
            if (!byPid.TryGetValue(pid, out var proc) || proc.CreationTimeFileTime != _failures[pid].CreationTime)
            {
                _failures.Remove(pid);
                changed = true;
            }
        }

        var resolutions = new Dictionary<Guid, ResolvedRoute>();
        foreach (var rule in rules)
        {
            if (rule.Enabled)
            {
                resolutions[rule.Id] = RouteResolver.Resolve(rule, adapters, vpnActive);
            }
        }

        // Catch-all policy for every user process without an explicit rule.
        var defaultSettings = _settings.DefaultRoute;
        AppRule? defaultRule = null;
        if (defaultSettings.Enabled)
        {
            var candidate = defaultSettings.ToRule();
            if (candidate.Enabled)
            {
                defaultRule = candidate;
            }
        }

        ResolvedRoute? defaultResolution = defaultRule is not null
            ? RouteResolver.Resolve(defaultRule, adapters, vpnActive)
            : null;

        foreach (var proc in processes.OrderBy(p => p.Pid))
        {
            if (ShouldSkip(proc))
            {
                continue;
            }

            var rule = ProcessMatcher.FindRule(rules, proc);

            if (rule is not null)
            {
                var res = resolutions[rule.Id];
                if (_attachments.TryGetValue(proc.Pid, out var existing))
                {
                    var ruleChanged = existing.IsDefaultRoute ||
                                      existing.RuleId != rule.Id ||
                                      !string.Equals(existing.RuleName, rule.Name, StringComparison.Ordinal);
                    var needsApply = ruleChanged ||
                                     existing.AppliedSignature != res.Signature ||
                                     existing.SkipLocal != _settings.SkipLocalDestinations ||
                                     existing.FailClosed != rule.FailClosed ||
                                     existing.BypassVpn != rule.BypassVpn;
                    if (needsApply)
                    {
                        ApplyRouteLocked(existing, rule, res, announceRuleChange: ruleChanged);
                        changed = true;
                    }

                    continue;
                }

                if (!rule.AutoAttach)
                {
                    continue;
                }

                if (_failures.TryGetValue(proc.Pid, out var explicitFailure) &&
                    explicitFailure.CreationTime == proc.CreationTimeFileTime &&
                    !explicitFailure.IsDefaultRoute &&
                    now < explicitFailure.NextRetryUtc)
                {
                    continue;
                }

                TryAttachLocked(proc, rule, res, now);
                changed = true;
                continue;
            }

            // No explicit rule matched: apply the catch-all route if it is enabled.
            if (defaultRule is not null && defaultResolution is not null)
            {
                var hasAttachment = _attachments.TryGetValue(proc.Pid, out var existing);
                var eligible = (hasAttachment && existing!.IsDefaultRoute) || CanAttachByDefault(proc);

                if (eligible)
                {
                    if (hasAttachment)
                    {
                        var needsApply = !existing!.IsDefaultRoute ||
                                         existing.RuleId is not null ||
                                         existing.AppliedSignature != defaultResolution.Signature ||
                                         existing.SkipLocal != _settings.SkipLocalDestinations ||
                                         existing.FailClosed != defaultRule.FailClosed ||
                                         existing.BypassVpn ||
                                         !string.Equals(existing.RuleName, defaultRule.Name, StringComparison.Ordinal);
                        if (needsApply)
                        {
                            ApplyDefaultRouteLocked(existing, defaultRule, defaultResolution);
                            changed = true;
                        }

                        continue;
                    }

                    // With the System fallback and the chosen adapter offline, injection would be a no-op
                    // for new processes; existing default attachments keep their mapping and are updated.
                    if (defaultResolution.Mode == ShimMode.System)
                    {
                        continue;
                    }

                    if (_failures.TryGetValue(proc.Pid, out var defaultFailure) &&
                        defaultFailure.CreationTime == proc.CreationTimeFileTime &&
                        now < defaultFailure.NextRetryUtc)
                    {
                        continue;
                    }

                    TryAttachLocked(proc, defaultRule, defaultResolution, now, isDefault: true);
                    changed = true;
                    continue;
                }

                // Process cannot be injected by the catch-all policy. An old explicit attachment (if any)
                // must still be returned to the system route.
                if (hasAttachment && existing!.RuleId is not null)
                {
                    ApplySystemLocked(existing);
                    _log.Info("engine", $"{existing.ProcessName} (PID {existing.Pid}): правило больше не действует — системный маршрут.");
                    changed = true;
                }

                continue;
            }

            // Neither an explicit rule nor the catch-all route applies to this process.
            if (_attachments.TryGetValue(proc.Pid, out var unmatched))
            {
                if (unmatched.IsDefaultRoute)
                {
                    ApplySystemLocked(unmatched);
                    _log.Debug("engine", $"{unmatched.ProcessName} (PID {unmatched.Pid}): маршрут для остальных приложений отключён — системный маршрут.");
                    changed = true;
                }
                else if (unmatched.RuleId is not null)
                {
                    ApplySystemLocked(unmatched);
                    _log.Info("engine", $"{unmatched.ProcessName} (PID {unmatched.Pid}): правило больше не действует — системный маршрут.");
                    changed = true;
                }
            }
        }

        if (changed)
        {
            RefreshCountersLocked();
            PublishRuntimeLocked();
        }
    }

    private bool TryAttachLocked(ProcessInfo proc, AppRule rule, ResolvedRoute resolution, DateTimeOffset now, bool isDefault = false)
    {
        var mapName = $"NetEngine.Shim.v1.{proc.Pid}";
        ShimChannel? channel = null;
        try
        {
            channel = ShimChannel.CreateOrOpen(mapName);
            channel.Write(true, resolution.Mode, resolution, _settings.SkipLocalDestinations, rule.FailClosed, rule.BypassVpn, rule.Name);

            var exePath = proc.PathAccessible ? proc.Path : (isDefault ? string.Empty : rule.ExecutablePath);
            if (string.IsNullOrWhiteSpace(exePath))
            {
                channel.Dispose();
                RegisterFailureLocked(proc, rule, "Путь к исполняемому файлу процесса недоступен (защищённый процесс или другая архитектура).", false, now, isDefault);
                return false;
            }

            var result = _injector.Inject(proc.Pid, exePath, mapName);
            if (!result.Success)
            {
                channel.Dispose();
                RegisterFailureLocked(proc, rule, result.Error, result.AccessDenied, now, isDefault);
                return false;
            }

            _attachments[proc.Pid] = new Attachment
            {
                Pid = proc.Pid,
                CreationTime = proc.CreationTimeFileTime,
                ProcessName = proc.Name,
                ProcessPath = exePath,
                RuleId = isDefault ? null : rule.Id,
                IsDefaultRoute = isDefault,
                RuleName = rule.Name,
                Channel = channel,
                Route = resolution,
                Mode = resolution.Mode,
                AdapterName = resolution.AdapterName,
                Reason = resolution.Reason,
                UsedFallback = resolution.UsedFallback,
                BypassVpn = rule.BypassVpn,
                SkipLocal = _settings.SkipLocalDestinations,
                FailClosed = rule.FailClosed,
                AppliedSignature = resolution.Signature,
            };
            channel = null;
            _failures.Remove(proc.Pid);
            if (isDefault)
            {
                _log.Debug("engine", $"Остальные приложения: подключён {proc.Name} (PID {proc.Pid}) → {resolution.Reason}.");
            }
            else
            {
                _log.Info("engine", $"Подключён {proc.Name} (PID {proc.Pid}) → правило «{rule.Name}»: {resolution.Reason}.");
            }

            return true;
        }
        catch (Exception ex)
        {
            channel?.Dispose();
            RegisterFailureLocked(proc, rule, ex.Message, false, now, isDefault);
            return false;
        }
    }

    private void RegisterFailureLocked(ProcessInfo proc, AppRule rule, string error, bool accessDenied, DateTimeOffset now, bool isDefault = false)
    {
        var isNew = !_failures.TryGetValue(proc.Pid, out var old) ||
                    old.CreationTime != proc.CreationTimeFileTime ||
                    !string.Equals(old.Error, error, StringComparison.Ordinal) ||
                    old.IsDefaultRoute != isDefault;
        _failures[proc.Pid] = new FailureRecord
        {
            CreationTime = proc.CreationTimeFileTime,
            RuleId = isDefault ? Guid.Empty : rule.Id,
            IsDefaultRoute = isDefault,
            RuleName = rule.Name,
            ProcessName = proc.Name,
            Error = error,
            AccessDenied = accessDenied,
            TimeUtc = now,
            NextRetryUtc = now.AddSeconds(isDefault ? 300 : accessDenied ? 60 : 30),
        };

        if (!isNew)
        {
            return;
        }

        if (isDefault)
        {
            // Catch-all injection inevitably meets protected/sandboxed processes; keep those out of the
            // visible failure list and only note them in the debug log.
            _log.Debug("engine", $"Фоновая маршрутизация: не удалось подключить {proc.Name} (PID {proc.Pid}): {error}");
        }
        else
        {
            _log.Warn("engine", $"Не удалось подключить {proc.Name} (PID {proc.Pid}) к правилу «{rule.Name}»: {error}");
        }
    }

    private void ApplyRouteLocked(Attachment att, AppRule rule, ResolvedRoute resolution, bool announceRuleChange)
    {
        var signatureChanged = att.AppliedSignature != resolution.Signature || att.RuleId != rule.Id || att.IsDefaultRoute;
        var oldReason = att.Reason;

        att.RuleId = rule.Id;
        att.IsDefaultRoute = false;
        att.RuleName = rule.Name;
        att.Route = resolution;
        att.Mode = resolution.Mode;
        att.AdapterName = resolution.AdapterName;
        att.Reason = resolution.Reason;
        att.UsedFallback = resolution.UsedFallback;
        att.BypassVpn = rule.BypassVpn;
        att.SkipLocal = _settings.SkipLocalDestinations;
        att.FailClosed = rule.FailClosed;
        att.Channel.Write(true, resolution.Mode, resolution, _settings.SkipLocalDestinations, rule.FailClosed, rule.BypassVpn, rule.Name);
        att.AppliedSignature = resolution.Signature;
        _failures.Remove(att.Pid);

        if (announceRuleChange)
        {
            _log.Info("engine", $"{att.ProcessName} (PID {att.Pid}) → правило «{rule.Name}»: {resolution.Reason}.");
        }
        else if (signatureChanged)
        {
            _log.Info("engine", $"{att.ProcessName} (PID {att.Pid}): {oldReason} → {resolution.Reason}.");
        }
    }

    private void ApplyDefaultRouteLocked(Attachment att, AppRule defaultRule, ResolvedRoute resolution)
    {
        var signatureChanged = !att.IsDefaultRoute ||
                               att.RuleId is not null ||
                               att.AppliedSignature != resolution.Signature ||
                               att.BypassVpn ||
                               !string.Equals(att.RuleName, defaultRule.Name, StringComparison.Ordinal);
        var oldReason = att.Reason;

        att.RuleId = null;
        att.IsDefaultRoute = true;
        att.RuleName = defaultRule.Name;
        att.Route = resolution;
        att.Mode = resolution.Mode;
        att.AdapterName = resolution.AdapterName;
        att.Reason = resolution.Reason;
        att.UsedFallback = resolution.UsedFallback;
        att.BypassVpn = false;
        att.SkipLocal = _settings.SkipLocalDestinations;
        att.FailClosed = defaultRule.FailClosed;
        att.Channel.Write(true, resolution.Mode, resolution, _settings.SkipLocalDestinations, defaultRule.FailClosed, bypassVpn: false, defaultRule.Name);
        att.AppliedSignature = resolution.Signature;
        _failures.Remove(att.Pid);

        if (signatureChanged)
        {
            _log.Debug("engine", $"Остальные приложения: {att.ProcessName} (PID {att.Pid}): {oldReason} → {resolution.Reason}.");
        }
    }

    private void ApplySystemLocked(Attachment att)
    {
        att.RuleId = null;
        att.IsDefaultRoute = false;
        att.RuleName = string.Empty;
        att.BypassVpn = false;
        att.UsedFallback = false;
        att.Route = new ResolvedRoute { Mode = ShimMode.System, Reason = "Системный маршрут" };
        att.Mode = ShimMode.System;
        att.AdapterName = string.Empty;
        att.Reason = "Системный маршрут";
        att.Channel.Write(true, ShimMode.System, null, _settings.SkipLocalDestinations, failClosed: true, bypassVpn: false, ruleName: string.Empty);
        att.AppliedSignature = "System|0|0|False|";
    }

    /// <summary>Whether a process without an explicit rule can be attached by the catch-all policy.</summary>
    private bool CanAttachByDefault(ProcessInfo proc)
    {
        if (ShouldSkip(proc) || !proc.PathAccessible || string.IsNullOrWhiteSpace(proc.Path))
        {
            return false;
        }

        if (DefaultProcessFilter.IsExcludedProcessName(proc.Name))
        {
            return false;
        }

        try
        {
            return _isCurrentUser(proc.Pid);
        }
        catch
        {
            return false;
        }
    }

    private static bool DefaultRouteEquals(DefaultRouteSettings a, DefaultRouteSettings b)
    {
        return a.Enabled == b.Enabled &&
               string.Equals(a.AdapterId, b.AdapterId, StringComparison.OrdinalIgnoreCase) &&
               a.Fallback == b.Fallback &&
               string.Equals(a.FallbackAdapterId, b.FallbackAdapterId, StringComparison.OrdinalIgnoreCase) &&
               a.FailClosed == b.FailClosed;
    }

    private static bool ShouldSkip(ProcessInfo proc)
    {
        if (proc.Pid <= 4 || proc.Pid == Environment.ProcessId)
        {
            return true;
        }

        var name = proc.Name;
        return string.Equals(name, "System", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "Idle", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "NetEngine.exe", StringComparison.OrdinalIgnoreCase) ||
               name.StartsWith("ne-inject", StringComparison.OrdinalIgnoreCase);
    }

    private RuntimeSnapshot BuildSnapshotLocked()
    {
        var attachments = _attachments.Values
            .OrderBy(a => a.RuleName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(a => a.Pid)
            .Select(a => new AttachmentInfo
            {
                Pid = a.Pid,
                ProcessName = a.ProcessName,
                RuleId = a.RuleId,
                RuleName = a.RuleName,
                Mode = a.Mode,
                AdapterName = a.AdapterName,
                Reason = a.Reason,
                SocketsBound = a.SocketsBound,
                SocketsBlocked = a.SocketsBlocked,
                UsedFallback = a.UsedFallback,
                BypassVpn = a.BypassVpn,
                IsDefaultRoute = a.IsDefaultRoute,
            })
            .ToList();

        var failures = _failures
            .Where(kv => !kv.Value.IsDefaultRoute)
            .OrderByDescending(kv => kv.Value.TimeUtc)
            .Select(kv => new InjectionFailure
            {
                Pid = kv.Key,
                ProcessName = kv.Value.ProcessName,
                RuleId = kv.Value.RuleId,
                RuleName = kv.Value.RuleName,
                Error = kv.Value.Error,
                AccessDenied = kv.Value.AccessDenied,
                TimeUtc = kv.Value.TimeUtc,
            })
            .ToList();

        return new RuntimeSnapshot
        {
            Attachments = attachments,
            Failures = failures,
            UpdatedAtUtc = DateTimeOffset.UtcNow,
        };
    }

    private void PublishRuntimeLocked()
    {
        RuntimeSnapshot snapshot;
        try
        {
            snapshot = BuildSnapshotLocked();
        }
        catch (Exception ex)
        {
            _log.Debug("engine", $"Не удалось собрать снимок состояния: {ex.Message}");
            return;
        }

        try
        {
            RuntimeUpdated?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            _log.Debug("engine", $"Ошибка обработчика состояния: {ex.Message}");
        }
    }

    private void SafeDispose(Attachment att)
    {
        try
        {
            att.Channel.Write(active: true, ShimMode.System, null, skipLocal: true, failClosed: true, bypassVpn: false, ruleName: string.Empty);
        }
        catch
        {
            // The process may already be gone.
        }

        try
        {
            att.Channel.Dispose();
        }
        catch
        {
            // Ignore.
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (IsRunning)
            {
                StopLocked("Движок остановлен при закрытии приложения.");
            }

            _disposed = true;
            _rules.Changed -= OnRulesChanged;
            _network.AdaptersUpdated -= OnAdaptersUpdated;
        }
    }
}
