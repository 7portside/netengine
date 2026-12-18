using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using NetEngine.App.Services;
using NetEngine.App.ViewModels;
using NetEngine.App.Views;

namespace NetEngine.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly AppHost _host;
    private readonly Dictionary<string, UserControl> _pages = new();
    private TrayService? _tray;
    private string _currentPage = "dashboard";
    private bool _exitRequested;
    private bool _balloonShown;

    public MainWindow(MainViewModel vm, AppHost host)
    {
        InitializeComponent();
        _vm = vm;
        _host = host;
        DataContext = vm;

        SourceInitialized += (_, _) => ApplyDarkTitleBar();
        Closing += OnClosing;

        _pages["dashboard"] = new DashboardView();
        _pages["rules"] = new RulesView();
        _pages["networks"] = new NetworksView();
        _pages["logs"] = new LogsView();
        _pages["settings"] = new SettingsView();

        ShowPage("dashboard");
    }

    public void AttachTray(TrayService tray) => _tray = tray;

    private void ApplyDarkTitleBar()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            var enabled = 1;
            // DWMWA_USE_IMMERSIVE_DARK_MODE: 20 on Windows 10 2004+, 19 on older builds.
            if (DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
            }
        }
        catch
        {
            // Cosmetic only.
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsInitialized || _vm is null)
        {
            return;
        }

        if (sender == NavRules)
        {
            ShowPage("rules");
        }
        else if (sender == NavNetworks)
        {
            ShowPage("networks");
        }
        else if (sender == NavLogs)
        {
            ShowPage("logs");
        }
        else if (sender == NavSettings)
        {
            ShowPage("settings");
        }
        else
        {
            ShowPage("dashboard");
        }
    }

    public void ShowPage(string key)
    {
        if (!_pages.TryGetValue(key, out var page))
        {
            return;
        }

        _currentPage = key;
        PageHost.Content = page;

        var (title, subtitle) = key switch
        {
            "rules" => ("Приложения", "Каждому приложению — своя сеть. Порядок правил задаёт приоритет"),
            "networks" => ("Сети", "Автоматический поиск адаптеров и проверка интернета"),
            "logs" => ("Журнал", "События движка, инжектора и проверок сети"),
            "settings" => ("Настройки", "Сканирование, проверки, VPN и обслуживание"),
            _ => ("Панель управления", "Сети, приложения и маршруты в одном месте"),
        };

        HeaderTitle.Text = title;
        HeaderSubtitle.Text = subtitle;

        var radio = key switch
        {
            "rules" => NavRules,
            "networks" => NavNetworks,
            "logs" => NavLogs,
            "settings" => NavSettings,
            _ => NavDashboard,
        };
        if (radio.IsChecked != true)
        {
            radio.IsChecked = true;
        }
    }

    private async void EngineToggle_Click(object sender, RoutedEventArgs e)
    {
        await _vm.ToggleEngineAsync();
    }

    private void Admin_Click(object sender, RoutedEventArgs e)
    {
        _vm.RelaunchElevated();
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        RequestExitFromTray();
    }

    public void RequestExitFromTray()
    {
        _exitRequested = true;
        Application.Current.Shutdown();
    }

    public void ShowFromTray()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exitRequested)
        {
            return;
        }

        if (_host.Settings.MinimizeToTrayOnClose)
        {
            e.Cancel = true;
            Hide();
            if (!_balloonShown)
            {
                _balloonShown = true;
                _tray?.ShowMinimizedBalloon();
            }

            return;
        }

        _exitRequested = true;
        e.Cancel = true;
        Dispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown()));
    }
}
