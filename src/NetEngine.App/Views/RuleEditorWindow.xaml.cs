using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using NetEngine.Core.Models;
using NetEngine.Core.Routing;

namespace NetEngine.App.Views;

public partial class RuleEditorWindow : Window
{
    private sealed class TargetChoice
    {
        public RouteTargetKind Kind { get; init; }
        public string Id { get; init; } = string.Empty;
        public string Display { get; init; } = string.Empty;
        public AdapterInfo? Adapter { get; init; }
        public bool IsVpn => Adapter?.IsVpn == true;
    }

    private sealed class FallbackChoice
    {
        public FallbackMode Mode { get; init; }
        public string Display { get; init; } = string.Empty;
    }

    private readonly AppRule _rule;
    private readonly bool _isNew;
    private readonly IReadOnlyList<AdapterInfo> _adapters;
    private readonly AppSettings _settings;
    private readonly List<TargetChoice> _fallbackAdapterChoices = new();
    private bool _loading = true;

    private const string BypassAvailableText =
        "Трафик приложения идёт напрямую через выбранную сеть, даже когда включён VPN. Остальные приложения остаются в VPN. Если сеть пропадёт при активном VPN — трафик остановится, а не уйдёт в VPN.";

    public AppRule? ResultRule { get; private set; }

    public RuleEditorWindow(AppRule rule, bool isNew, IReadOnlyList<AdapterInfo> adapters, AppSettings settings)
    {
        InitializeComponent();
        _rule = rule.Clone();
        _isNew = isNew;
        _adapters = adapters;
        _settings = settings;

        TitleText.Text = isNew ? "Новое правило" : "Редактирование правила";
        SaveButton.Content = isNew ? "Добавить правило" : "Сохранить правило";

        BuildChoices();
        PopulateFields();
        _loading = false;
        UpdateInteractivity();

        Loaded += (_, _) =>
        {
            FormScroll.ScrollToTop();
            NameBox.Focus();
            NameBox.CaretIndex = NameBox.Text.Length;
        };
    }

    private void BuildChoices()
    {
        var targets = new List<TargetChoice>
        {
            new() { Kind = RouteTargetKind.System, Display = "Системный маршрут (как в Windows, может использовать VPN)" },
            new() { Kind = RouteTargetKind.Block, Display = "Блокировать трафик (разрешены только локальные подключения)" },
        };

        foreach (var adapter in _adapters.Where(a => a.IsActive).OrderBy(a => a.IsVpn ? 1 : 0).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            targets.Add(new TargetChoice
            {
                Kind = RouteTargetKind.Adapter,
                Id = adapter.Id,
                Adapter = adapter,
                Display = FormatAdapter(adapter),
            });
        }

        if (_rule.TargetKind == RouteTargetKind.Adapter &&
            !targets.Any(t => t.Kind == RouteTargetKind.Adapter && string.Equals(t.Id, _rule.AdapterId, StringComparison.OrdinalIgnoreCase)))
        {
            var hint = string.IsNullOrWhiteSpace(_rule.AdapterNameHint) ? "Сеть не найдена" : _rule.AdapterNameHint;
            targets.Add(new TargetChoice
            {
                Kind = RouteTargetKind.Adapter,
                Id = _rule.AdapterId,
                Adapter = null,
                Display = $"{hint} · не в сети (сохранённая сеть)",
            });
        }

        TargetCombo.ItemsSource = targets;

        // Fallback adapter list: all active adapters, excluding the primary one is done dynamically.
        _fallbackAdapterChoices.Clear();
        foreach (var adapter in _adapters.Where(a => a.IsActive).OrderBy(a => a.IsVpn ? 1 : 0).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            _fallbackAdapterChoices.Add(new TargetChoice
            {
                Kind = RouteTargetKind.Adapter,
                Id = adapter.Id,
                Adapter = adapter,
                Display = FormatAdapter(adapter),
            });
        }

        if (_rule.Fallback == FallbackMode.Adapter &&
            !string.IsNullOrWhiteSpace(_rule.FallbackAdapterId) &&
            !_fallbackAdapterChoices.Any(c => string.Equals(c.Id, _rule.FallbackAdapterId, StringComparison.OrdinalIgnoreCase)))
        {
            var hint = string.IsNullOrWhiteSpace(_rule.FallbackAdapterNameHint) ? "Сеть не найдена" : _rule.FallbackAdapterNameHint;
            _fallbackAdapterChoices.Add(new TargetChoice
            {
                Kind = RouteTargetKind.Adapter,
                Id = _rule.FallbackAdapterId,
                Adapter = null,
                Display = $"{hint} · не в сети (сохранённая сеть)",
            });
        }

        FallbackCombo.ItemsSource = new List<FallbackChoice>
        {
            new() { Mode = FallbackMode.Block, Display = "Блокировать (рекомендуется для VPN)" },
            new() { Mode = FallbackMode.System, Display = "Системный маршрут (возможен VPN)" },
            new() { Mode = FallbackMode.Adapter, Display = "Другая сеть" },
        };
    }

    private static string FormatAdapter(AdapterInfo adapter)
    {
        var address = adapter.HasIPv4 ? adapter.PrimaryIPv4 : adapter.HasIPv6 ? adapter.PrimaryIPv6 : "без IP";
        var text = $"{adapter.Name} · {AdapterClassifier.KindLabel(adapter.Kind, adapter.IsVpn)} · {address}";
        if (adapter.IsVpn)
        {
            text += " · VPN";
        }

        if (!adapter.IsAvailable)
        {
            text += adapter.IsActive ? " · проверка не пройдена" : " · не в сети";
        }

        return text;
    }

    private void PopulateFields()
    {
        NameBox.Text = _rule.Name;
        ExeBox.Text = _rule.ExecutablePath;
        ProcessesBox.Text = string.Join(", ", _rule.ProcessNames);
        ArgsBox.Text = _rule.LaunchArguments;
        WorkDirBox.Text = _rule.WorkingDirectory;

        var targetChoices = (List<TargetChoice>)TargetCombo.ItemsSource;
        TargetCombo.SelectedItem = _rule.TargetKind switch
        {
            RouteTargetKind.Adapter => targetChoices.FirstOrDefault(t => t.Kind == RouteTargetKind.Adapter && string.Equals(t.Id, _rule.AdapterId, StringComparison.OrdinalIgnoreCase)),
            RouteTargetKind.Block => targetChoices.First(t => t.Kind == RouteTargetKind.Block),
            _ => targetChoices.First(t => t.Kind == RouteTargetKind.System),
        } ?? targetChoices.First();

        var fallbackChoices = (List<FallbackChoice>)FallbackCombo.ItemsSource;
        FallbackCombo.SelectedItem = fallbackChoices.FirstOrDefault(f => f.Mode == _rule.Fallback) ?? fallbackChoices[0];

        BypassToggle.IsChecked = _rule.BypassVpn;
        FailClosedToggle.IsChecked = _rule.FailClosed;
        AutoAttachToggle.IsChecked = _rule.AutoAttach;

        RefreshFallbackAdapters(_rule.FallbackAdapterId);
    }

    private void RefreshFallbackAdapters(string? selectId)
    {
        var primary = TargetCombo.SelectedItem as TargetChoice;
        var items = _fallbackAdapterChoices
            .Where(c => !(primary?.Kind == RouteTargetKind.Adapter && primary.Adapter is not null && string.Equals(c.Id, primary.Id, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        // Keep the stored fallback visible even if it equals the primary (validator will complain or user will notice).
        if (!string.IsNullOrWhiteSpace(selectId) &&
            !items.Any(c => string.Equals(c.Id, selectId, StringComparison.OrdinalIgnoreCase)))
        {
            var stored = _fallbackAdapterChoices.FirstOrDefault(c => string.Equals(c.Id, selectId, StringComparison.OrdinalIgnoreCase));
            if (stored is not null)
            {
                items.Add(stored);
            }
        }

        FallbackAdapterCombo.ItemsSource = items;
        FallbackAdapterCombo.SelectedItem = items.FirstOrDefault(c => string.Equals(c.Id, selectId, StringComparison.OrdinalIgnoreCase)) ?? items.FirstOrDefault();
    }

    private void UpdateInteractivity()
    {
        var target = TargetCombo.SelectedItem as TargetChoice;
        var isAdapter = target?.Kind == RouteTargetKind.Adapter;
        var canBypass = isAdapter && target?.Adapter is not null && !target.Adapter.IsVpn;

        BypassToggle.IsEnabled = canBypass;
        if (!canBypass)
        {
            BypassToggle.IsChecked = false;
        }

        BypassCard.Opacity = canBypass ? 1.0 : 0.55;
        BypassHint.Text = canBypass
            ? BypassAvailableText
            : !isAdapter
                ? "Обход VPN работает только при направлении через конкретную сеть. Для системного маршрута и блокировки тумблер не используется."
                : target?.Adapter is null
                    ? "Сохранённая сеть сейчас не в сети. Когда она появится, обход VPN можно будет включить."
                    : "Выбрана VPN-сеть: трафик уже идёт в VPN. Чтобы обходить VPN, выберите физическую сеть (Wi-Fi, Ethernet или USB-модем).";

        FallbackCombo.IsEnabled = isAdapter;
        var fallbackIsAdapter = isAdapter && FallbackCombo.SelectedItem is FallbackChoice { Mode: FallbackMode.Adapter };
        FallbackAdapterCombo.IsEnabled = fallbackIsAdapter;
        FallbackHint.Text = !isAdapter
            ? "Для системного маршрута и блокировки резервный режим не используется."
            : fallbackIsAdapter
                ? "Если выбранная сеть пропадёт, новые соединения пойдут через резервную сеть. Когда основная вернётся — приложение вернётся на неё."
                : "Резерв используется только пока выбранная сеть не в сети. Когда она вернётся, приложение вернётся на неё (для новых соединений).";
    }

    private void TargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        RefreshFallbackAdapters((FallbackAdapterCombo.SelectedItem as TargetChoice)?.Id);
        UpdateInteractivity();
    }

    private void FallbackCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (FallbackCombo.SelectedItem is FallbackChoice { Mode: FallbackMode.Adapter } && FallbackAdapterCombo.SelectedItem is null)
        {
            RefreshFallbackAdapters(null);
        }

        UpdateInteractivity();
    }

    private void BypassToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (BypassToggle.IsChecked == true && FallbackCombo.SelectedItem is FallbackChoice { Mode: FallbackMode.System })
        {
            // A safe default for torrents: when the direct network is gone, stop instead of silently using the VPN.
            FallbackCombo.SelectedItem = ((List<FallbackChoice>)FallbackCombo.ItemsSource).First(f => f.Mode == FallbackMode.Block);
        }
    }

    private void BrowseExe_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите приложение",
            Filter = "Исполняемые файлы (*.exe)|*.exe|Все файлы (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        ExeBox.Text = dialog.FileName;
        var fileName = Path.GetFileName(dialog.FileName);
        if (string.IsNullOrWhiteSpace(NameBox.Text))
        {
            NameBox.Text = Path.GetFileNameWithoutExtension(dialog.FileName);
        }

        var parts = ProcessesBox.Text
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (!parts.Contains(fileName, StringComparer.OrdinalIgnoreCase))
        {
            parts.Add(fileName);
            ProcessesBox.Text = string.Join(", ", parts);
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        HideError();

        var target = TargetCombo.SelectedItem as TargetChoice;
        if (target is null)
        {
            ShowError("Выберите направление трафика.");
            return;
        }

        var result = _rule.Clone();
        result.Name = NameBox.Text.Trim();
        result.ExecutablePath = ExeBox.Text.Trim();
        result.ProcessNames = ProcessesBox.Text
            .Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        result.TargetKind = target.Kind;
        if (target.Kind == RouteTargetKind.Adapter)
        {
            result.AdapterId = target.Adapter?.Id ?? target.Id;
            result.AdapterNameHint = target.Adapter?.Name ?? result.AdapterNameHint;
        }

        result.Fallback = target.Kind == RouteTargetKind.Adapter && FallbackCombo.SelectedItem is FallbackChoice fallback
            ? fallback.Mode
            : FallbackMode.Block;
        if (result.Fallback == FallbackMode.Adapter)
        {
            var fallbackAdapter = FallbackAdapterCombo.SelectedItem as TargetChoice;
            result.FallbackAdapterId = fallbackAdapter?.Id ?? string.Empty;
            result.FallbackAdapterNameHint = fallbackAdapter?.Adapter?.Name ?? _rule.FallbackAdapterNameHint;
        }

        result.BypassVpn = target.Kind == RouteTargetKind.Adapter && target.Adapter is not null && !target.Adapter.IsVpn && BypassToggle.IsChecked == true;
        result.FailClosed = FailClosedToggle.IsChecked == true;
        result.AutoAttach = AutoAttachToggle.IsChecked == true;
        result.LaunchArguments = ArgsBox.Text.Trim();
        result.WorkingDirectory = WorkDirBox.Text.Trim();
        result.Normalize();

        var errors = result.Validate();
        if (errors.Count > 0)
        {
            ShowError(string.Join(" ", errors));
            return;
        }

        ResultRule = result;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            try
            {
                DragMove();
            }
            catch
            {
                // Ignore drag errors.
            }
        }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            DialogResult = false;
            e.Handled = true;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        ErrorPanel.Visibility = Visibility.Collapsed;
        ErrorText.Text = string.Empty;
    }
}
