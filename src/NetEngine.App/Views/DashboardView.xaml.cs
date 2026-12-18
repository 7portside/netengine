using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NetEngine.App.ViewModels;
using NetEngine.Core.Models;

namespace NetEngine.App.Views;

public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private MainWindow? HostWindow => Window.GetWindow(this) as MainWindow;

    private void Refresh_Click(object sender, RoutedEventArgs e) => Vm?.RefreshNetworks();

    private void OpenRules_Click(object sender, RoutedEventArgs e) => HostWindow?.ShowPage("rules");

    private void OpenSettings_Click(object sender, RoutedEventArgs e) => HostWindow?.ShowPage("settings");

    private void PresetSteam_Click(object sender, MouseButtonEventArgs e) => OpenPreset(RulePreset.Steam);

    private void PresetTorrent_Click(object sender, MouseButtonEventArgs e) => OpenPreset(RulePreset.Torrents);

    private void OpenPreset(RulePreset preset)
    {
        if (Vm is null || HostWindow is null)
        {
            return;
        }

        RuleDialogService.CreatePreset(HostWindow, Vm, preset);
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
