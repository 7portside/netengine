using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Forms;
using NetEngine.App.ViewModels;
using NetEngine.Core.Models;

namespace NetEngine.App.Services;

/// <summary>System tray icon with live speed tooltip and a context menu.</summary>
public sealed class TrayService : IDisposable
{
    private readonly MainWindow _window;
    private readonly MainViewModel _vm;
    private readonly AppHost _host;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Icon _iconOn;
    private readonly Icon _iconOff;
    private readonly Icon _iconIdle;
    private bool _disposed;

    public TrayService(MainWindow window, MainViewModel vm, AppHost host)
    {
        _window = window;
        _vm = vm;
        _host = host;

        _iconOn = LoadIcon("tray-on.ico");
        _iconOff = LoadIcon("tray-off.ico");
        _iconIdle = LoadIcon("app.ico");

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false,
            Renderer = new ToolStripProfessionalRenderer(new DarkColorTable()),
            BackColor = Color.FromArgb(17, 26, 44),
            ForeColor = Color.FromArgb(241, 245, 251),
            Font = new Font("Segoe UI", 9.5f),
        };
        _menu.Opening += (_, _) => RebuildMenu();

        _notifyIcon = new NotifyIcon
        {
            Icon = _iconOff,
            Text = "NetEngine",
            Visible = true,
            ContextMenuStrip = _menu,
        };
        _notifyIcon.DoubleClick += (_, _) => ShowWindow();
        _notifyIcon.BalloonTipClicked += (_, _) => ShowWindow();

        _vm.PropertyChanged += OnVmPropertyChanged;
        UpdateTray();
    }

    private static Icon LoadIcon(string fileName)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", fileName);
        if (File.Exists(path))
        {
            return new Icon(path);
        }

        return SystemIcons.Application;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(MainViewModel.EngineRunning) or nameof(MainViewModel.TotalSpeedText))
        {
            UpdateTray();
        }
    }

    public void UpdateTray()
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.Icon = _vm.EngineRunning ? _iconOn : _iconOff;
        var text = _vm.EngineRunning
            ? $"NetEngine: движок работает. {_vm.ActiveAdapterCount} сетей. {_vm.TotalSpeedText}"
            : $"NetEngine: движок остановлен. {_vm.ActiveAdapterCount} сетей.";
        if (text.Length > 63)
        {
            text = text[..63];
        }

        _notifyIcon.Text = text;
    }

    private void RebuildMenu()
    {
        _menu.Items.Clear();

        var open = new ToolStripMenuItem("Открыть NetEngine") { Font = new Font(_menu.Font, System.Drawing.FontStyle.Bold) };
        open.Click += (_, _) => ShowWindow();
        _menu.Items.Add(open);
        _menu.Items.Add(new ToolStripSeparator());

        var toggle = new ToolStripMenuItem(_vm.EngineRunning ? "Остановить движок" : "Запустить движок");
        toggle.Click += (_, _) => _window.Dispatcher.BeginInvoke(new Action(async () => await _vm.ToggleEngineAsync()));
        _menu.Items.Add(toggle);

        if (_vm.Adapters.Count(a => a.IsActive) > 0)
        {
            _menu.Items.Add(new ToolStripSeparator());
            foreach (var adapter in _vm.Adapters.Where(a => a.IsActive).Take(6))
            {
                var line = $"{adapter.Name} · {adapter.KindLabel} · {adapter.SpeedText}" + (adapter.SpeedUnitText.Length > 0 ? " Мбит/с" : string.Empty);
                if (adapter.IsVpn)
                {
                    line += " · VPN";
                }

                if (!adapter.IsAvailable)
                {
                    line += " · нет интернета";
                }

                _menu.Items.Add(new ToolStripMenuItem(line) { Enabled = false });
            }
        }

        _menu.Items.Add(new ToolStripSeparator());
        var summary = _vm.EngineRunning
            ? $"Правил: {_vm.EnabledRuleCount} · процессов: {_vm.AttachmentCount}"
            : "Маршрутизация выключена";
        _menu.Items.Add(new ToolStripMenuItem(summary) { Enabled = false });
        _menu.Items.Add(new ToolStripSeparator());

        var exit = new ToolStripMenuItem("Выход");
        exit.Click += (_, _) => _window.Dispatcher.BeginInvoke(new Action(() => _window.RequestExitFromTray()));
        _menu.Items.Add(exit);
    }

    public void ShowMinimizedBalloon()
    {
        try
        {
            _notifyIcon.ShowBalloonTip(2500, "NetEngine свёрнут в трей", "Движок продолжает работать. Двойной клик по значку вернёт окно.", ToolTipIcon.Info);
        }
        catch
        {
            // Balloon tips can be disabled by the system; ignore.
        }
    }

    private void ShowWindow()
    {
        _window.Dispatcher.BeginInvoke(new Action(() => _window.ShowFromTray()));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _vm.PropertyChanged -= OnVmPropertyChanged;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _iconOn.Dispose();
        _iconOff.Dispose();
        if (!ReferenceEquals(_iconIdle, SystemIcons.Application))
        {
            _iconIdle.Dispose();
        }
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        public override Color MenuBorder => Color.FromArgb(46, 64, 94);
        public override Color MenuItemBorder => Color.FromArgb(56, 189, 248);
        public override Color MenuItemSelected => Color.FromArgb(27, 39, 64);
        public override Color MenuItemSelectedGradientBegin => Color.FromArgb(27, 39, 64);
        public override Color MenuItemSelectedGradientEnd => Color.FromArgb(27, 39, 64);
        public override Color ToolStripDropDownBackground => Color.FromArgb(17, 26, 44);
        public override Color ImageMarginGradientBegin => Color.FromArgb(17, 26, 44);
        public override Color ImageMarginGradientMiddle => Color.FromArgb(17, 26, 44);
        public override Color ImageMarginGradientEnd => Color.FromArgb(17, 26, 44);
        public override Color SeparatorDark => Color.FromArgb(38, 52, 78);
        public override Color SeparatorLight => Color.FromArgb(38, 52, 78);
    }
}
