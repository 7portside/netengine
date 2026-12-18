using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using NetEngine.App.Services;
using NetEngine.App.ViewModels;

namespace NetEngine.App;

public partial class App : Application
{
    private AppHost? _host;
    private MainViewModel? _vm;
    private MainWindow? _window;
    private TrayService? _tray;
    private SingleInstance? _singleInstance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        DispatcherUnhandledException += OnDispatcherUnhandledException;

        var minimizedArg = e.Args.Any(a => string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase));
        var elevatedArg = e.Args.Any(a => string.Equals(a, "--elevated", StringComparison.OrdinalIgnoreCase));

        // An elevated relaunch is started by the old instance just before it exits; give the old
        // process a few seconds to release the single-instance mutex.
        _singleInstance = new SingleInstance("NetEngine.App.v1", elevatedArg ? 6000 : 0);
        if (!_singleInstance.IsFirstInstance)
        {
            _singleInstance.Dispose();
            _singleInstance = null;
            Shutdown(0);
            return;
        }

        try
        {
            _host = new AppHost();
            _vm = new MainViewModel(_host);
            _vm.Initialize();

            _window = new MainWindow(_vm, _host);
            MainWindow = _window;
            _tray = new TrayService(_window, _vm, _host);
            _window.AttachTray(_tray);
            _vm.RequestExit += ExitApplication;

            _singleInstance.ActivationRequested += () =>
                Dispatcher.BeginInvoke(new Action(() => _window?.ShowFromTray()));

            _host.StartServices();

            var startMinimized = minimizedArg || _host.Settings.StartMinimizedToTray;
            if (!startMinimized)
            {
                _window.Show();
            }

            _vm.StartEngineInBackgroundIfNeeded();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось запустить NetEngine:\n" + ex.Message, "NetEngine", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            _host?.Log.Error("app", $"Необработанная ошибка интерфейса: {e.Exception.Message}", e.Exception);
            _vm?.ShowToast("Непредвиденная ошибка: " + e.Exception.Message, isError: true);
        }
        catch
        {
            // Ignore logging failures.
        }

        e.Handled = true;
    }

    public void ExitApplication()
    {
        try
        {
            _vm?.Shutdown();
        }
        catch
        {
            // Ignore.
        }

        _tray?.Dispose();
        _tray = null;
        Shutdown(0);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        DispatcherUnhandledException -= OnDispatcherUnhandledException;
        _tray?.Dispose();
        _tray = null;
        _host?.Dispose();
        _host = null;
        _singleInstance?.Dispose();
        _singleInstance = null;
        base.OnExit(e);
    }
}
