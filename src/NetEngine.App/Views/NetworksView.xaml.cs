using System.Windows;
using System.Windows.Controls;
using NetEngine.App.ViewModels;

namespace NetEngine.App.Views;

public partial class NetworksView : UserControl
{
    public NetworksView()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
            {
                ShowInactiveToggle.IsChecked = vm.Settings.ShowInactiveAdapters;
                InactivePanel.Visibility = vm.Settings.ShowInactiveAdapters ? Visibility.Visible : Visibility.Collapsed;
            }
        };
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void Refresh_Click(object sender, RoutedEventArgs e) => Vm?.RefreshNetworks();

    private void ShowInactive_Click(object sender, RoutedEventArgs e)
    {
        InactivePanel.Visibility = ShowInactiveToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }
}
