using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NetEngine.App.ViewModels;
using NetEngine.Core.Models;
using NetEngine.Core.Services;

namespace NetEngine.App.Views;

public partial class SettingsView : UserControl
{
    private bool _initialized;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (!_initialized)
            {
                _initialized = true;
                LoadFromSettings();
            }
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private MainWindow? HostWindow => Window.GetWindow(this) as MainWindow;

    private void LoadFromSettings()
    {
        if (Vm is null)
        {
            return;
        }

        var s = Vm.Settings;
        StartEngineToggle.IsChecked = s.StartEngineOnLaunch;
        StartMinimizedToggle.IsChecked = s.StartMinimizedToTray;
        MinimizeToTrayToggle.IsChecked = s.MinimizeToTrayOnClose;
        AutoStartToggle.IsChecked = s.AutoStartWithWindows;
        RequireProbeToggle.IsChecked = s.RequireInternetProbe;
        SkipLocalToggle.IsChecked = s.SkipLocalDestinations;
        DefaultFailClosedToggle.IsChecked = s.DefaultFailClosed;

        SelectByTag(ProcessScanCombo, s.ProcessScanIntervalMs);
        SelectByTag(NetworkScanCombo, s.NetworkScanIntervalMs);

        ProbeIntervalBox.Text = s.ProbeIntervalSeconds.ToString(CultureInfo.InvariantCulture);
        ProbeTimeoutBox.Text = s.ProbeTimeoutMs.ToString(CultureInfo.InvariantCulture);
        ProbeV4Box.Text = string.Join(Environment.NewLine, s.ProbeTargetsV4);
        ProbeV6Box.Text = string.Join(Environment.NewLine, s.ProbeTargetsV6);
        VpnPatternsBox.Text = string.Join(Environment.NewLine, s.VpnPatterns);

        DataPathText.Text = Vm.DataDirectory;
        NativeStatusText.Text = Vm.NativeRuntimeStatus;

        var elevated = Vm.IsElevated;
        RelaunchElevatedButton.Visibility = elevated ? Visibility.Collapsed : Visibility.Visible;
        ElevationHint.Text = elevated
            ? "NetEngine запущен от имени администратора: можно подключать правила к приложениям, запущенным с повышенными правами."
            : "NetEngine работает с обычными правами. Приложения, запущенные от администратора (некоторые игры и лаунчеры), не удастся подключить без перезапуска от администратора.";
    }

    private static void SelectByTag(ComboBox combo, int value)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (item.Tag is string tag && int.TryParse(tag, out var parsed) && parsed == value)
            {
                combo.SelectedItem = item;
                return;
            }
        }

        combo.SelectedIndex = 0;
    }

    private static int ReadTag(ComboBox combo, int fallback)
    {
        return combo.SelectedItem is ComboBoxItem { Tag: string tag } && int.TryParse(tag, out var value) ? value : fallback;
    }

    private static bool TryParseInt(TextBox box, int fallback, int min, int max, string fieldName, out int value, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(box.Text))
        {
            value = fallback;
            return true;
        }

        if (!int.TryParse(box.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            error = $"Поле «{fieldName}» должно быть целым числом.";
            return false;
        }

        if (value < min || value > max)
        {
            error = $"Поле «{fieldName}» должно быть в диапазоне от {min} до {max}.";
            return false;
        }

        return true;
    }

    private static List<string> ReadLines(TextBox box) => box.Text
        .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();

    private AppSettings? BuildSettingsFromUi(out string error)
    {
        error = string.Empty;
        var vm = Vm!;
        var current = vm.Settings;

        if (!TryParseInt(ProbeIntervalBox, current.ProbeIntervalSeconds, 5, 600, "Интервал проверки", out var probeInterval, out error))
        {
            return null;
        }

        if (!TryParseInt(ProbeTimeoutBox, current.ProbeTimeoutMs, 250, 10_000, "Таймаут проверки", out var probeTimeout, out error))
        {
            return null;
        }

        var v4 = ReadLines(ProbeV4Box);
        if (v4.Count == 0)
        {
            error = "Укажите хотя бы одну цель проверки IPv4 (например, 1.1.1.1:443).";
            return null;
        }

        foreach (var target in v4)
        {
            if (!ProbeTarget.TryParse(target, out var parsed))
            {
                error = $"Некорректная цель IPv4: «{target}». Формат: адрес:порт.";
                return null;
            }

            if (parsed.Address is not null && parsed.Address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                error = $"Цель «{target}» является IPv6-адресом и должна быть в списке IPv6.";
                return null;
            }
        }

        var v6 = ReadLines(ProbeV6Box);
        foreach (var target in v6)
        {
            if (!ProbeTarget.TryParse(target, out var parsed))
            {
                error = $"Некорректная цель IPv6: «{target}». Формат: [адрес]:порт.";
                return null;
            }

            if (parsed.Address is not null && parsed.Address.AddressFamily == AddressFamily.InterNetwork)
            {
                error = $"Цель «{target}» является IPv4-адресом и должна быть в списке IPv4.";
                return null;
            }
        }

        return new AppSettings
        {
            StartEngineOnLaunch = StartEngineToggle.IsChecked == true,
            StartMinimizedToTray = StartMinimizedToggle.IsChecked == true,
            MinimizeToTrayOnClose = MinimizeToTrayToggle.IsChecked == true,
            AutoStartWithWindows = AutoStartToggle.IsChecked == true,
            ShowInactiveAdapters = current.ShowInactiveAdapters,
            ProcessScanIntervalMs = ReadTag(ProcessScanCombo, current.ProcessScanIntervalMs),
            NetworkScanIntervalMs = ReadTag(NetworkScanCombo, current.NetworkScanIntervalMs),
            ProbeIntervalSeconds = probeInterval,
            ProbeTimeoutMs = probeTimeout,
            RequireInternetProbe = RequireProbeToggle.IsChecked == true,
            ProbeTargetsV4 = v4,
            ProbeTargetsV6 = v6,
            SkipLocalDestinations = SkipLocalToggle.IsChecked == true,
            DefaultFailClosed = DefaultFailClosedToggle.IsChecked == true,
            VpnPatterns = ReadLines(VpnPatternsBox),
        };
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        var draft = BuildSettingsFromUi(out var error);
        if (draft is null)
        {
            Vm.ShowToast(error, isError: true);
            return;
        }

        Vm.SaveSettings(draft);
        LoadFromSettings();
    }

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        LoadFromSettings();
        Vm?.ShowToast("Изменения сброшены к сохранённым настройкам.");
    }

    private void OpenData_Click(object sender, RoutedEventArgs e) => Vm?.OpenDataFolder();

    private void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        try
        {
            var path = Vm.CreateDiagnosticsReport();
            Vm.ShowToast($"Диагностика сохранена: {path}");
            Vm.OpenInExplorer(Path.GetDirectoryName(path) ?? Vm.DataDirectory);
        }
        catch (Exception ex)
        {
            Vm.ShowToast("Не удалось собрать диагностику: " + ex.Message, isError: true);
        }
    }

    private void ExportRules_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null)
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Экспорт правил",
            Filter = "JSON (*.json)|*.json",
            FileName = "netengine-rules.json",
            InitialDirectory = Vm.DataDirectory,
        };
        if (dialog.ShowDialog(HostWindow) != true)
        {
            return;
        }

        try
        {
            Vm.ExportRulesToFile(dialog.FileName);
            Vm.ShowToast($"Правила экспортированы: {dialog.FileName}");
        }
        catch (Exception ex)
        {
            Vm.ShowToast("Не удалось экспортировать правила: " + ex.Message, isError: true);
        }
    }

    private void ImportRules_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null || HostWindow is null)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "Импорт правил",
            Filter = "JSON (*.json)|*.json|Все файлы (*.*)|*.*",
            CheckFileExists = true,
            InitialDirectory = Vm.DataDirectory,
        };
        if (dialog.ShowDialog(HostWindow) != true)
        {
            return;
        }

        var confirmed = ConfirmWindow.Ask(
            HostWindow,
            "Импортировать правила?",
            $"Правила из файла «{Path.GetFileName(dialog.FileName)}» будут добавлены к текущим. Существующие правила останутся на месте; импортированные получат новые идентификаторы.",
            "Импортировать");
        if (!confirmed)
        {
            return;
        }

        try
        {
            Vm.ImportRulesFromFile(dialog.FileName);
        }
        catch (Exception ex)
        {
            Vm.ShowToast("Не удалось импортировать правила: " + ex.Message, isError: true);
        }
    }

    private void RelaunchElevated_Click(object sender, RoutedEventArgs e)
    {
        Vm?.RelaunchElevated();
    }
}
