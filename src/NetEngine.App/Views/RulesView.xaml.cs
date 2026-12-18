using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NetEngine.App.ViewModels;
using NetEngine.Core.Models;

namespace NetEngine.App.Views;

public partial class RulesView : UserControl
{
    public RulesView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private MainWindow? HostWindow => Window.GetWindow(this) as MainWindow;

    private void AddRule_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && HostWindow is not null)
        {
            RuleDialogService.CreateEmpty(HostWindow, Vm);
        }
    }

    private void OpenDefaultRouteSettings_Click(object sender, RoutedEventArgs e) => HostWindow?.ShowPage("settings");

    private void PresetSteam_Click(object sender, RoutedEventArgs e) => OpenPreset(RulePreset.Steam);

    private void PresetTorrent_Click(object sender, RoutedEventArgs e) => OpenPreset(RulePreset.Torrents);

    private void OpenPreset(RulePreset preset)
    {
        if (Vm is not null && HostWindow is not null)
        {
            RuleDialogService.CreatePreset(HostWindow, Vm, preset);
        }
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is FrameworkElement { DataContext: RuleItemVm item })
        {
            Vm.MoveRule(item, -1);
        }
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is FrameworkElement { DataContext: RuleItemVm item })
        {
            Vm.MoveRule(item, +1);
        }
    }

    private void EnabledToggle_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is ToggleButton toggle && toggle.DataContext is RuleItemVm item)
        {
            Vm.SetRuleEnabled(item, toggle.IsChecked == true);
        }
    }

    private void EditRule_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && HostWindow is not null && sender is FrameworkElement { DataContext: RuleItemVm item })
        {
            RuleDialogService.Edit(HostWindow, Vm, item.Rule);
        }
    }

    private void DeleteRule_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null || HostWindow is null || sender is not FrameworkElement { DataContext: RuleItemVm item })
        {
            return;
        }

        var confirmed = ConfirmWindow.Ask(
            HostWindow,
            "Удалить правило?",
            $"Правило «{item.Name}» будет удалено. Уже подключённые процессы перейдут на системный маршрут при следующих новых соединениях.",
            "Удалить",
            danger: true);

        if (confirmed)
        {
            Vm.DeleteRule(item);
        }
    }

    private async void LaunchRule_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is FrameworkElement { DataContext: RuleItemVm item })
        {
            await Vm.LaunchRuleAsync(item);
        }
    }

    private async void AttachRule_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not null && sender is FrameworkElement { DataContext: RuleItemVm item })
        {
            await Vm.AttachRuleNowAsync(item);
        }
    }
}
