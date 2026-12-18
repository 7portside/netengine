using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Media;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;

namespace NetEngine.App.ViewModels;

/// <summary>Observable wrapper around an immutable AdapterInfo snapshot, with a small speed history.</summary>
public sealed class AdapterItemVm : ObservableObject
{
    private readonly List<double> _history = new();
    private AdapterInfo _model;

    public AdapterInfo Model => _model;
    public string Id => _model.Id;
    public string Name => _model.Name;
    public string Description => _model.Description;
    public bool IsVpn => _model.IsVpn;
    public bool IsActive => _model.IsActive;
    public bool IsAvailable => _model.IsAvailable;
    public bool IsSystemDefault => _model.IsSystemDefault;
    public bool ShowInactive => !IsActive;

    public string KindLabel => AdapterClassifier.KindLabel(_model.Kind, _model.IsVpn);
    public string KindUpper => KindLabel.ToUpperInvariant();
    public string KindGlyph => KindGlyphFor(_model.Kind);

    public string StatusShort
    {
        get
        {
            if (!_model.IsActive)
            {
                return "Не в сети";
            }

            if (_model.IsAvailable)
            {
                return _model.StatusReason.Contains("проверка", StringComparison.OrdinalIgnoreCase) ? "Проверка…" : "В сети";
            }

            return "Нет интернета";
        }
    }

    public Brush StatusBrush => !_model.IsActive ? UiTheme.Muted : _model.IsAvailable ? UiTheme.Green : UiTheme.Amber;
    public Brush StatusBg => !_model.IsActive ? UiTheme.MutedSoft : _model.IsAvailable ? UiTheme.GreenSoft : UiTheme.AmberSoft;
    public Brush StatusBorder => !_model.IsActive ? UiTheme.MutedBorder : _model.IsAvailable ? UiTheme.GreenBorder : UiTheme.AmberBorder;

    public string StatusReason => _model.StatusReason;
    public string Ipv4Text => _model.IPv4Addresses.Count > 0 ? string.Join(", ", _model.IPv4Addresses) : "—";
    public string Ipv6Text => _model.IPv6Addresses.Count > 0 ? string.Join(", ", _model.IPv6Addresses) : "—";
    public string GatewaysText => _model.Gateways.Count > 0 ? string.Join(", ", _model.Gateways) : "—";
    public string DnsText => _model.DnsServers.Count > 0 ? string.Join(", ", _model.DnsServers) : "—";
    public string IfIndexText => $"{_model.IfIndexV4} / {_model.IfIndexV6}";
    public string MacText => string.IsNullOrEmpty(_model.MacAddress) ? "—" : _model.MacAddress;
    public string PrimaryAddress => _model.HasIPv4 ? _model.PrimaryIPv4 : _model.HasIPv6 ? _model.PrimaryIPv6 : "без IP-адреса";
    public string GatewayLabel => _model.HasGateway ? $"шлюз {_model.PrimaryGateway}" : _model.IsVpn ? "VPN-туннель" : "без шлюза";
    public string DescriptionLine => string.IsNullOrWhiteSpace(_model.Description) ? $"ifIndex {_model.PrimaryIfIndex}" : $"{_model.Description} · ifIndex {_model.PrimaryIfIndex}";

    public string LinkSpeedText
    {
        get
        {
            var bps = _model.LinkSpeedBps;
            if (bps <= 0)
            {
                return "—";
            }

            if (bps >= 1_000_000_000)
            {
                return string.Format(CultureInfo.CurrentCulture, "{0:0.#} Гбит/с", bps / 1_000_000_000.0);
            }

            return string.Format(CultureInfo.CurrentCulture, "{0:0.#} Мбит/с", bps / 1_000_000.0);
        }
    }

    public double RxMbps => _model.RxMbps;
    public double TxMbps => _model.TxMbps;
    public bool HasTraffic => _model.RxMbps + _model.TxMbps > 0.02;

    public string SpeedText => HasTraffic
        ? $"↓ {FormatMbps(_model.RxMbps)}   ↑ {FormatMbps(_model.TxMbps)}"
        : "↓ 0   ↑ 0";

    public string SpeedUnitText => HasTraffic ? "Мбит/с" : string.Empty;
    public string RxTotalText => FormatBytes(_model.RxBytes);
    public string TxTotalText => FormatBytes(_model.TxBytes);
    public string SparklinePoints { get; private set; } = string.Empty;

    public AdapterItemVm(AdapterInfo model)
    {
        _model = model;
        SeedHistory();
    }

    private void SeedHistory()
    {
        _history.Clear();
        for (var i = 0; i < 18; i++)
        {
            _history.Add(Math.Max(0, _model.RxMbps));
        }
    }

    public void Update(AdapterInfo info)
    {
        _model = info;

        if (!info.IsActive || !info.IsUp)
        {
            _history.Add(0);
        }
        else
        {
            _history.Add(Math.Max(0, info.RxMbps));
        }

        while (_history.Count > 28)
        {
            _history.RemoveAt(0);
        }

        SparklinePoints = BuildSparkline();
        OnPropertyChanged(string.Empty);
    }

    private string BuildSparkline()
    {
        if (_history.Count < 2)
        {
            return string.Empty;
        }

        const double width = 128;
        const double height = 28;
        var max = Math.Max(1.0, _history.Max());
        var parts = new List<string>(_history.Count);
        for (var i = 0; i < _history.Count; i++)
        {
            var x = width * i / (_history.Count - 1);
            var y = height - 2 - (_history[i] / max) * (height - 5);
            parts.Add($"{x.ToString("0.#", CultureInfo.InvariantCulture)},{y.ToString("0.#", CultureInfo.InvariantCulture)}");
        }

        return string.Join(" ", parts);
    }

    public static string FormatMbps(double value) => value switch
    {
        >= 100 => value.ToString("0", CultureInfo.CurrentCulture),
        >= 10 => value.ToString("0.0", CultureInfo.CurrentCulture),
        >= 0.1 => value.ToString("0.00", CultureInfo.CurrentCulture),
        > 0 => value.ToString("0.000", CultureInfo.CurrentCulture),
        _ => "0",
    };

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} Б";
        }

        double value = bytes;
        string[] units = { "КБ", "МБ", "ГБ", "ТБ" };
        var unit = -1;
        do
        {
            value /= 1024;
            unit++;
        }
        while (value >= 1024 && unit < units.Length - 1);

        return string.Format(CultureInfo.CurrentCulture, value >= 100 ? "{0:0} {1}" : value >= 10 ? "{0:0.0} {1}" : "{0:0.00} {1}", value, units[unit]);
    }

    public static string KindGlyphFor(AdapterKind kind) => kind switch
    {
        AdapterKind.WiFi => "\uE701",
        AdapterKind.Ethernet => "\uE839",
        AdapterKind.UsbTether => "\uE8EA",
        AdapterKind.Vpn => "\uE83D",
        _ => "\uE774",
    };
}
