using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Threading.Tasks;
using NetEngine.Core.Models;
using NetEngine.Core.Services;

namespace NetEngine.App.Services;

/// <summary>Composition root: owns services and persists settings/rules.</summary>
public sealed class AppHost : IDisposable
{
    public AppPaths Paths { get; }
    public LogService Log { get; }
    public ConfigStore Config { get; }
    public RuleStore Rules { get; }
    public ShimInjector Injector { get; }
    public NetworkMonitorService Network { get; }
    public EngineService Engine { get; }
    public AppSettings Settings { get; private set; }
    public bool IsElevated { get; }
    public string Version { get; }
    public bool IsDisposed { get; private set; }

    public AppHost()
    {
        Paths = new AppPaths();
        Log = new LogService(Paths);
        Config = new ConfigStore(Paths, Log);
        Settings = Config.LoadSettings();

        // The registry is the source of truth for autostart.
        Settings.AutoStartWithWindows = AutoStartService.IsEnabled();

        Rules = new RuleStore(Config, Log);
        Injector = new ShimInjector(Log);
        Network = new NetworkMonitorService(Log, Settings);
        Engine = new EngineService(Log, Rules, Network, Injector, Settings);

        IsElevated = CheckElevated();
        Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0.1.0";

        Log.Info("app", $"NetEngine {Version} запущен. Права администратора: {(IsElevated ? "да" : "нет")}. Данные: {Paths.DataDirectory}");
        if (!Injector.IsAvailable)
        {
            Log.Warn("app", $"Нативные компоненты не найдены в «{Injector.NativeRoot}». Маршрутизация работать не будет, пока проект не собран полностью (scripts\\build.ps1).");
        }
    }

    public void StartServices()
    {
        Network.Start();
    }

    public async Task TryStartEngineAsync()
    {
        try
        {
            await Task.Run(() => Engine.Start()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Error("engine", $"Не удалось запустить движок: {ex.Message}", ex);
        }
    }

    public void SaveSettings(AppSettings newSettings)
    {
        newSettings.Normalize();
        Settings = newSettings.Clone();
        Config.SaveSettings(Settings);

        try
        {
            AutoStartService.SetEnabled(Settings.AutoStartWithWindows, Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty);
        }
        catch (Exception ex)
        {
            Log.Warn("settings", $"Не удалось изменить автозагрузку: {ex.Message}");
        }

        Network.UpdateSettings(Settings);
        Engine.UpdateSettings(Settings);
        Log.Info("settings", "Настройки сохранены.");
    }

    /// <summary>Starts an elevated copy of NetEngine. Returns false if the user cancelled UAC or launch failed.</summary>
    public bool RestartElevated(out string error)
    {
        error = string.Empty;
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                error = "Не удалось определить путь к NetEngine.exe.";
                return false;
            }

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true,
                Verb = "runas",
                Arguments = "--elevated",
                WorkingDirectory = AppContext.BaseDirectory,
            };
            Process.Start(psi);
            return true;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            error = "Запуск от имени администратора отменён.";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool CheckElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (IsDisposed)
        {
            return;
        }

        IsDisposed = true;
        try
        {
            Engine.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("app", $"Ошибка остановки движка: {ex.Message}");
        }

        try
        {
            Network.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("app", $"Ошибка остановки монитора сетей: {ex.Message}");
        }

        Log.Info("app", "NetEngine завершён.");
    }
}
