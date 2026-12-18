using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using NetEngine.Core.Interop;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;

namespace NetEngine.Core.Services;

/// <summary>
/// Discovers adapters continuously, samples interface counters, classifies adapters and probes
/// each one for real internet connectivity through that specific interface (like net-merge does).
/// Runs while the app is open, independently of the engine start/stop switch.
/// </summary>
public sealed class NetworkMonitorService : IDisposable
{
    private readonly LogService _log;
    private readonly object _gate = new();
    private readonly object _timerLock = new();
    private readonly Dictionary<string, RateState> _rates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _probeSignatures = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, ProbeRecord> _probes = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _probing = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly NetworkAddressChangedEventHandler _addressChangedHandler;
    private readonly NetworkAvailabilityChangedEventHandler _availabilityChangedHandler;

    private AppSettings _settings;
    private List<AdapterInfo> _raw = new();
    private IReadOnlyList<AdapterInfo> _snapshot = Array.Empty<AdapterInfo>();
    private Timer? _timer;
    private long _probeEpoch;
    private DateTimeOffset _lastErrorLog = DateTimeOffset.MinValue;
    private bool _started;
    private bool _disposed;

    public event Action<IReadOnlyList<AdapterInfo>>? AdaptersUpdated;

    public NetworkMonitorService(LogService log, AppSettings settings)
    {
        _log = log;
        _settings = settings.Clone();
        _addressChangedHandler = (_, _) => TriggerScan();
        _availabilityChangedHandler = (_, _) => TriggerScan();
        Publish(ScanOnce());
    }

    public IReadOnlyList<AdapterInfo> Adapters
    {
        get
        {
            lock (_gate)
            {
                return _snapshot;
            }
        }
    }

    public DateTimeOffset LastScanUtc { get; private set; }

    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }

        _started = true;
        NetworkChange.NetworkAddressChanged += _addressChangedHandler;
        NetworkChange.NetworkAvailabilityChanged += _availabilityChangedHandler;
        RestartTimer();
        Publish(ScanOnce());
    }

    public void UpdateSettings(AppSettings settings)
    {
        var old = _settings;
        var newSettings = settings.Clone();
        var probeChanged = ProbeSettingsChanged(old, newSettings);
        var intervalChanged = old.NetworkScanIntervalMs != newSettings.NetworkScanIntervalMs;

        _settings = newSettings;
        if (probeChanged)
        {
            InvalidateProbes();
        }

        if (_started && intervalChanged)
        {
            RestartTimer();
        }

        if (_started)
        {
            Publish(ScanOnce());
        }
    }

    public void InvalidateProbes()
    {
        Interlocked.Increment(ref _probeEpoch);
        _probes.Clear();
        _probing.Clear();
        lock (_gate)
        {
            _probeSignatures.Clear();
        }
    }

    /// <summary>Forces an immediate rescan (also used by the UI refresh button).</summary>
    public IReadOnlyList<AdapterInfo> Refresh()
    {
        var snapshot = ScanOnce();
        Publish(snapshot);
        return snapshot;
    }

    private static bool ProbeSettingsChanged(AppSettings a, AppSettings b)
    {
        return a.RequireInternetProbe != b.RequireInternetProbe ||
               a.ProbeIntervalSeconds != b.ProbeIntervalSeconds ||
               a.ProbeTimeoutMs != b.ProbeTimeoutMs ||
               !a.ProbeTargetsV4.SequenceEqual(b.ProbeTargetsV4, StringComparer.OrdinalIgnoreCase) ||
               !a.ProbeTargetsV6.SequenceEqual(b.ProbeTargetsV6, StringComparer.OrdinalIgnoreCase) ||
               !a.VpnPatterns.SequenceEqual(b.VpnPatterns, StringComparer.OrdinalIgnoreCase);
    }

    private void RestartTimer()
    {
        lock (_timerLock)
        {
            if (_disposed)
            {
                return;
            }

            _timer?.Dispose();
            var interval = Math.Clamp(_settings.NetworkScanIntervalMs, 500, 30_000);
            _timer = new Timer(_ => TriggerScan(), null, interval, interval);
        }
    }

    private void TriggerScan()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            Publish(ScanOnce());
        }
        catch (Exception ex)
        {
            ThrottledLogError("net", $"Ошибка сканирования сетей: {ex.Message}", ex);
        }
    }

    private void Publish(IReadOnlyList<AdapterInfo> snapshot)
    {
        try
        {
            AdaptersUpdated?.Invoke(snapshot);
        }
        catch (Exception ex)
        {
            ThrottledLogError("net", $"Ошибка обработчика списка сетей: {ex.Message}", ex);
        }
    }

    private void ThrottledLogError(string source, string message, Exception? ex = null)
    {
        var now = DateTimeOffset.UtcNow;
        if (now - _lastErrorLog < TimeSpan.FromSeconds(30))
        {
            return;
        }

        _lastErrorLog = now;
        _log.Error(source, message, ex);
    }

    private IReadOnlyList<AdapterInfo> ScanOnce()
    {
        lock (_gate)
        {
            var settings = _settings;
            var now = DateTimeOffset.UtcNow;
            var raw = DiscoverRaw(settings, now);
            _raw = raw;
            LastScanUtc = now;

            var snapshot = BuildSnapshotLocked(raw, settings);
            _snapshot = snapshot;

            ScheduleProbes(snapshot, settings);
            return snapshot;
        }
    }

    private List<AdapterInfo> DiscoverRaw(AppSettings settings, DateTimeOffset now)
    {
        var result = new List<AdapterInfo>();
        NetworkInterface[] interfaces;
        try
        {
            interfaces = NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (Exception ex)
        {
            ThrottledLogError("net", $"NetworkInterface.GetAllNetworkInterfaces: {ex.Message}", ex);
            return result;
        }

        var bestV4 = IpHelper.GetBestInterfaceIndex(IPAddress.Parse("1.1.1.1"));
        var bestV6 = IpHelper.GetBestInterfaceIndex(IPAddress.Parse("2606:4700:4700::1111"));

        foreach (var nif in interfaces)
        {
            try
            {
                if (AdapterClassifier.IsFilterInterface(nif.Name, nif.Description))
                {
                    continue;
                }

                var (kind, isVpn, _) = AdapterClassifier.Classify(nif.Name, nif.Description, nif.NetworkInterfaceType, settings.VpnPatterns);
                if (kind == AdapterKind.Loopback)
                {
                    continue;
                }

                var props = nif.GetIPProperties();
                var v4 = new List<string>();
                var v6 = new List<string>();
                foreach (var ua in props.UnicastAddresses)
                {
                    var addr = ua.Address;
                    if (addr.AddressFamily == AddressFamily.InterNetwork)
                    {
                        if (!addr.ToString().StartsWith("169.254.", StringComparison.Ordinal) && !IPAddress.Any.Equals(addr))
                        {
                            v4.Add(addr.ToString());
                        }
                    }
                    else if (addr.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        var s = addr.ToString();
                        if (!addr.IsIPv6LinkLocal && !addr.IsIPv6Multicast && !IPAddress.IPv6Any.Equals(addr))
                        {
                            v6.Add(s);
                        }
                    }
                }

                var gatewaysV4 = new List<string>();
                var gatewaysV6 = new List<string>();
                var gateways = new List<string>();
                foreach (var gw in props.GatewayAddresses)
                {
                    var addr = gw.Address;
                    if (addr is null || IPAddress.Any.Equals(addr) || IPAddress.IPv6Any.Equals(addr))
                    {
                        continue;
                    }

                    if (addr.AddressFamily == AddressFamily.InterNetwork)
                    {
                        if (!gatewaysV4.Contains(addr.ToString()))
                        {
                            gatewaysV4.Add(addr.ToString());
                            gateways.Add(addr.ToString());
                        }
                    }
                    else if (addr.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        if (!gatewaysV6.Contains(addr.ToString()))
                        {
                            gatewaysV6.Add(addr.ToString());
                            gateways.Add(addr.ToString());
                        }
                    }
                }

                var dns = props.DnsAddresses
                    .Where(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6)
                    .Select(a => a.ToString())
                    .Distinct()
                    .ToList();

                var ifIndexV4 = 0;
                var ifIndexV6 = 0;
                try
                {
                    ifIndexV4 = props.GetIPv4Properties()?.Index ?? 0;
                }
                catch (NetworkInformationException)
                {
                    // IPv4 can be disabled on this adapter.
                }

                try
                {
                    ifIndexV6 = props.GetIPv6Properties()?.Index ?? 0;
                }
                catch (NetworkInformationException)
                {
                    // IPv6 can be disabled on this adapter.
                }

                if (ifIndexV4 == 0)
                {
                    ifIndexV4 = ifIndexV6;
                }

                if (ifIndexV6 == 0)
                {
                    ifIndexV6 = ifIndexV4;
                }

                var isUp = nif.OperationalStatus == OperationalStatus.Up;
                var hasIp = v4.Count > 0 || v6.Count > 0;
                var hasGateway = gatewaysV4.Count > 0 || (isVpn && gatewaysV6.Count > 0);
                var isEligible = isUp && hasIp && (isVpn || hasGateway);
                var isSystemDefault = isEligible && ((bestV4 > 0 && bestV4 == ifIndexV4) || (v4.Count == 0 && bestV6 > 0 && bestV6 == ifIndexV6));

                var (rxBytes, txBytes) = GetCounters(nif);
                var (rxMbps, txMbps) = UpdateRate(nif.Id, rxBytes, txBytes, now);

                result.Add(new AdapterInfo
                {
                    Id = nif.Id,
                    Name = nif.Name,
                    Description = nif.Description,
                    Kind = kind,
                    IsVpn = isVpn,
                    IsUp = isUp,
                    IsOperational = isEligible,
                    HasGateway = gatewaysV4.Count > 0,
                    IPv4Addresses = v4,
                    IPv6Addresses = v6,
                    Gateways = gateways,
                    DnsServers = dns,
                    IfIndexV4 = ifIndexV4,
                    IfIndexV6 = ifIndexV6,
                    MacAddress = FormatMac(nif.GetPhysicalAddress()),
                    LinkSpeedBps = nif.Speed,
                    RxBytes = rxBytes,
                    TxBytes = txBytes,
                    RxMbps = rxMbps,
                    TxMbps = txMbps,
                    IsSystemDefault = isSystemDefault,
                    IsEligible = isEligible,
                    IsActive = isEligible,
                });
            }
            catch (Exception ex)
            {
                ThrottledLogError("net", $"Не удалось прочитать параметры адаптера «{nif.Name}»: {ex.Message}", ex);
            }
        }

        var alive = result.Select(a => a.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _rates.Keys.Where(id => !alive.Contains(id)).ToList())
        {
            _rates.Remove(stale);
        }

        return result
            .OrderByDescending(a => a.IsActive)
            .ThenBy(a => a.Kind switch
            {
                AdapterKind.UsbTether => 0,
                AdapterKind.Ethernet => 1,
                AdapterKind.WiFi => 2,
                AdapterKind.Vpn => 3,
                _ => 4,
            })
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private List<AdapterInfo> BuildSnapshotLocked(List<AdapterInfo> raw, AppSettings settings)
    {
        var list = new List<AdapterInfo>(raw.Count);
        foreach (var a in raw)
        {
            _probes.TryGetValue(a.Id, out var rec);
            ProbeStatus pv4;
            ProbeStatus pv6;
            var avail = a.IsEligible;

            if (!settings.RequireInternetProbe)
            {
                pv4 = ProbeStatus.Disabled;
                pv6 = ProbeStatus.Disabled;
            }
            else
            {
                pv4 = a.HasIPv4 ? rec?.V4 ?? ProbeStatus.Unknown : ProbeStatus.Disabled;
                pv6 = a.HasIPv6 ? rec?.V6 ?? ProbeStatus.Unknown : ProbeStatus.Disabled;

                if (a.IsEligible)
                {
                    var good4 = a.HasIPv4 && pv4 is ProbeStatus.Ok or ProbeStatus.Unknown;
                    var good6 = a.HasIPv6 && pv6 is ProbeStatus.Ok or ProbeStatus.Unknown;
                    avail = good4 || good6;
                }
                else
                {
                    avail = false;
                }
            }

            var probeError = pv4 == ProbeStatus.Failed ? rec?.ErrorV4 ?? string.Empty : string.Empty;
            if (string.IsNullOrEmpty(probeError) && pv6 == ProbeStatus.Failed)
            {
                probeError = rec?.ErrorV6 ?? string.Empty;
            }

            string reason;
            if (!a.IsUp)
            {
                reason = "Не подключён";
            }
            else if (!a.HasIPv4 && !a.HasIPv6)
            {
                reason = "Нет IP-адреса";
            }
            else if (!a.IsVpn && !a.HasGateway)
            {
                reason = "Нет шлюза по умолчанию";
            }
            else if (!avail)
            {
                reason = "Проверка интернета не пройдена" + (string.IsNullOrEmpty(probeError) ? string.Empty : $": {probeError}");
            }
            else
            {
                reason = "В сети";
                if (settings.RequireInternetProbe && ((pv4 == ProbeStatus.Unknown && a.HasIPv4) || (pv6 == ProbeStatus.Unknown && a.HasIPv6)))
                {
                    reason += " · проверка…";
                }

                if (a.IsSystemDefault)
                {
                    reason += " · системный маршрут";
                }
            }

            list.Add(a with
            {
                ProbeV4 = pv4,
                ProbeV6 = pv6,
                ProbeErrorV4 = rec?.ErrorV4 ?? string.Empty,
                ProbeErrorV6 = rec?.ErrorV6 ?? string.Empty,
                LastProbeUtc = rec?.CheckedAtUtc,
                IsAvailable = avail,
                StatusReason = reason,
            });
        }

        return list
            .OrderByDescending(a => a.IsActive)
            .ThenBy(a => a.Kind switch
            {
                AdapterKind.UsbTether => 0,
                AdapterKind.Ethernet => 1,
                AdapterKind.WiFi => 2,
                AdapterKind.Vpn => 3,
                _ => 4,
            })
            .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private void ScheduleProbes(IReadOnlyList<AdapterInfo> snapshot, AppSettings settings)
    {
        if (!settings.RequireInternetProbe || _disposed)
        {
            return;
        }

        var epoch = Interlocked.Read(ref _probeEpoch);
        var now = DateTimeOffset.UtcNow;
        foreach (var a in snapshot)
        {
            if (!a.IsEligible || (!a.HasIPv4 && !a.HasIPv6))
            {
                continue;
            }

            var sig = $"{a.PrimaryIPv4}|{a.IfIndexV4}|{a.PrimaryIPv6}|{a.IfIndexV6}";
            var signatureChanged = false;
            if (_probeSignatures.TryGetValue(a.Id, out var oldSig))
            {
                if (!string.Equals(oldSig, sig, StringComparison.Ordinal))
                {
                    signatureChanged = true;
                }
            }
            else
            {
                signatureChanged = true;
            }

            if (signatureChanged)
            {
                _probeSignatures[a.Id] = sig;
                _probes.TryRemove(a.Id, out _);
            }

            _probes.TryGetValue(a.Id, out var rec);
            var fresh = rec is not null && rec.CheckedAtUtc is not null && !signatureChanged &&
                        now - rec.CheckedAtUtc.Value < TimeSpan.FromSeconds(settings.ProbeIntervalSeconds);
            if (fresh)
            {
                continue;
            }

            StartProbe(a, settings, epoch);
        }
    }

    private void StartProbe(AdapterInfo adapter, AppSettings settings, long epoch)
    {
        var key = $"{epoch}:{adapter.Id}";
        if (!_probing.TryAdd(key, 0))
        {
            return;
        }

        var targetsV4 = new List<string>(settings.ProbeTargetsV4);
        var targetsV6 = new List<string>(settings.ProbeTargetsV6);
        var timeoutMs = settings.ProbeTimeoutMs;
        var token = _disposeCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                (ProbeStatus, string) r4 = adapter.HasIPv4
                    ? await ProbeFamilyAsync(AddressFamily.InterNetwork, adapter.IfIndexV4, targetsV4, timeoutMs, token).ConfigureAwait(false)
                    : (ProbeStatus.Disabled, string.Empty);
                (ProbeStatus, string) r6 = adapter.HasIPv6
                    ? await ProbeFamilyAsync(AddressFamily.InterNetworkV6, adapter.IfIndexV6, targetsV6, timeoutMs, token).ConfigureAwait(false)
                    : (ProbeStatus.Disabled, string.Empty);

                if (token.IsCancellationRequested || Interlocked.Read(ref _probeEpoch) != epoch)
                {
                    return;
                }

                var record = new ProbeRecord
                {
                    V4 = r4.Item1,
                    V6 = r6.Item1,
                    ErrorV4 = r4.Item2,
                    ErrorV6 = r6.Item2,
                    CheckedAtUtc = DateTimeOffset.UtcNow,
                };

                _probes.TryGetValue(adapter.Id, out var previous);
                _probes[adapter.Id] = record;
                LogProbeTransition(adapter, previous, record);

                IReadOnlyList<AdapterInfo> snapshot;
                lock (_gate)
                {
                    if (Interlocked.Read(ref _probeEpoch) != epoch)
                    {
                        return;
                    }

                    snapshot = BuildSnapshotLocked(_raw, _settings);
                    _snapshot = snapshot;
                }

                Publish(snapshot);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.Debug("probe", $"Проверка «{adapter.Name}» прервана: {ex.Message}");
            }
            catch (OperationCanceledException)
            {
                // App is closing.
            }
            finally
            {
                _probing.TryRemove(key, out _);
            }
        });
    }

    private void LogProbeTransition(AdapterInfo adapter, ProbeRecord? previous, ProbeRecord current)
    {
        if (previous is null || previous.CheckedAtUtc is null)
        {
            return;
        }

        var wasV4 = previous.V4 == ProbeStatus.Ok;
        var nowV4 = current.V4 == ProbeStatus.Ok;
        if (wasV4 != nowV4 && current.V4 != ProbeStatus.Disabled)
        {
            if (nowV4)
            {
                _log.Info("probe", $"Сеть «{adapter.Name}»: интернет через IPv4 доступен.");
            }
            else
            {
                _log.Warn("probe", $"Сеть «{adapter.Name}»: проверка IPv4 не пройдена ({current.ErrorV4}).");
            }
        }

        var wasV6 = previous.V6 == ProbeStatus.Ok;
        var nowV6 = current.V6 == ProbeStatus.Ok;
        if (wasV6 != nowV6 && current.V6 != ProbeStatus.Disabled)
        {
            if (nowV6)
            {
                _log.Info("probe", $"Сеть «{adapter.Name}»: интернет через IPv6 доступен.");
            }
            else
            {
                _log.Warn("probe", $"Сеть «{adapter.Name}»: проверка IPv6 не пройдена ({current.ErrorV6}).");
            }
        }
    }

    private static async Task<(ProbeStatus Status, string Error)> ProbeFamilyAsync(
        AddressFamily family, int ifIndex, IReadOnlyList<string> targets, int timeoutMs, CancellationToken ct)
    {
        if (targets.Count == 0)
        {
            return (ProbeStatus.Unknown, "цели проверки не заданы");
        }

        var lastError = "нет подходящих целей проверки";
        foreach (var text in targets)
        {
            ct.ThrowIfCancellationRequested();
            if (!ProbeTarget.TryParse(text, out var target))
            {
                lastError = $"некорректная цель «{text}»";
                continue;
            }

            if (target.Address is not null && target.Address.AddressFamily != family)
            {
                continue;
            }

            try
            {
                if (target.Address is not null)
                {
                    await ConnectOnceAsync(family, ifIndex, target.Address, target.Port, timeoutMs, ct).ConfigureAwait(false);
                    return (ProbeStatus.Ok, string.Empty);
                }

                var resolved = await Dns.GetHostAddressesAsync(target.Host, ct).ConfigureAwait(false);
                var address = resolved.FirstOrDefault(a => a.AddressFamily == family);
                if (address is null)
                {
                    lastError = $"{target.Host}: нет адреса для {family}";
                    continue;
                }

                await ConnectOnceAsync(family, ifIndex, address, target.Port, timeoutMs, ct).ConfigureAwait(false);
                return (ProbeStatus.Ok, string.Empty);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = DescribeProbeError(ex, timeoutMs);
            }
        }

        return (ProbeStatus.Failed, lastError);
    }

    private static async Task ConnectOnceAsync(AddressFamily family, int ifIndex, IPAddress address, int port, int timeoutMs, CancellationToken ct)
    {
        if (ifIndex <= 0)
        {
            throw new SocketException((int)SocketError.NetworkUnreachable);
        }

        using var socket = new Socket(family, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        IpHelper.SetUnicastInterface(socket, ifIndex);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException();
        }
    }

    private static string DescribeProbeError(Exception ex, int timeoutMs) => ex switch
    {
        TimeoutException => $"таймаут {timeoutMs} мс",
        SocketException se => se.SocketErrorCode switch
        {
            SocketError.TimedOut => $"таймаут {timeoutMs} мс",
            SocketError.NetworkUnreachable => "сеть недоступна",
            SocketError.HostUnreachable => "узел недоступен",
            SocketError.ConnectionRefused => "соединение отклонено",
            SocketError.NetworkDown => "интерфейс отключён",
            SocketError.AddressNotAvailable => "адрес недоступен",
            _ => se.SocketErrorCode.ToString(),
        },
        System.ComponentModel.Win32Exception we => $"Winsock: {we.NativeErrorCode}",
        _ => ex.Message,
    };

    private (long Rx, long Tx) GetCounters(NetworkInterface nif)
    {
        try
        {
            var stats = nif.GetIPv4Statistics();
            return (stats.BytesReceived, stats.BytesSent);
        }
        catch
        {
            try
            {
                var stats = nif.GetIPStatistics();
                return (stats.BytesReceived, stats.BytesSent);
            }
            catch
            {
                return (0, 0);
            }
        }
    }

    private (double RxMbps, double TxMbps) UpdateRate(string id, long rxBytes, long txBytes, DateTimeOffset now)
    {
        if (!_rates.TryGetValue(id, out var prev))
        {
            _rates[id] = new RateState(rxBytes, txBytes, now, 0, 0);
            return (0, 0);
        }

        var dt = (now - prev.TimeUtc).TotalSeconds;
        var dRx = Math.Max(0, rxBytes - prev.RxBytes);
        var dTx = Math.Max(0, txBytes - prev.TxBytes);
        if (dt <= 0.15)
        {
            return (prev.RxMbps, prev.TxMbps);
        }

        var rxMbps = dRx * 8.0 / dt / 1_000_000.0;
        var txMbps = dTx * 8.0 / dt / 1_000_000.0;
        var smoothRx = prev.RxMbps <= 0 ? rxMbps : prev.RxMbps * 0.45 + rxMbps * 0.55;
        var smoothTx = prev.TxMbps <= 0 ? txMbps : prev.TxMbps * 0.45 + txMbps * 0.55;
        _rates[id] = new RateState(rxBytes, txBytes, now, smoothRx, smoothTx);
        return (smoothRx, smoothTx);
    }

    private static string FormatMac(PhysicalAddress address)
    {
        var bytes = address.GetAddressBytes();
        return bytes.Length == 0 ? string.Empty : string.Join("-", bytes.Select(b => b.ToString("X2")));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_started)
        {
            NetworkChange.NetworkAddressChanged -= _addressChangedHandler;
            NetworkChange.NetworkAvailabilityChanged -= _availabilityChangedHandler;
        }

        lock (_timerLock)
        {
            _timer?.Dispose();
            _timer = null;
        }

        _disposeCts.Cancel();
        _disposeCts.Dispose();
    }

    private sealed record RateState(long RxBytes, long TxBytes, DateTimeOffset TimeUtc, double RxMbps, double TxMbps);
}
