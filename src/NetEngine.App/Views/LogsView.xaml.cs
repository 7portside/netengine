using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using NetEngine.App.ViewModels;

namespace NetEngine.App.Views;

public partial class LogsView : UserControl
{
    private MainViewModel? _subscribedVm;

    public LogsView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribedVm is not null || DataContext is not MainViewModel vm)
        {
            return;
        }

        _subscribedVm = vm;
        vm.VisibleLogs.CollectionChanged += OnVisibleLogsChanged;
        ScrollToEnd();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribedVm is null)
        {
            return;
        }

        _subscribedVm.VisibleLogs.CollectionChanged -= OnVisibleLogsChanged;
        _subscribedVm = null;
    }

    private void OnVisibleLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (AutoScrollToggle.IsChecked == true)
        {
            ScrollToEnd();
        }
    }

    private void ScrollToEnd()
    {
        if (LogList.Items.Count > 0)
        {
            LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        (DataContext as MainViewModel)?.ClearLogView();
    }

    private void OpenLogsFolder_Click(object sender, RoutedEventArgs e)
    {
        (DataContext as MainViewModel)?.OpenLogsFolder();
    }
}
