namespace NetEngine.Core.Services;

/// <summary>Well-known locations used by NetEngine. All state is per-user and portable via NETENGINE_DATA_DIR.</summary>
public sealed class AppPaths
{
    public string DataDirectory { get; }
    public string LogDirectory { get; }
    public string SettingsFile => Path.Combine(DataDirectory, "settings.json");
    public string RulesFile => Path.Combine(DataDirectory, "rules.json");
    public string RuntimeDirectory { get; }
    public string DiagnosticsDirectory { get; }

    public AppPaths(string? dataDirectory = null)
    {
        var envDir = Environment.GetEnvironmentVariable("NETENGINE_DATA_DIR");
        var root = dataDirectory
                   ?? (!string.IsNullOrWhiteSpace(envDir) ? envDir : null)
                   ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NetEngine");
        DataDirectory = Path.GetFullPath(root);
        LogDirectory = Path.Combine(DataDirectory, "logs");
        RuntimeDirectory = Path.Combine(DataDirectory, "run");
        DiagnosticsDirectory = Path.Combine(DataDirectory, "diagnostics");
        EnsureDirectories();
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(RuntimeDirectory);
        Directory.CreateDirectory(DiagnosticsDirectory);
    }

    public string LogFile => Path.Combine(LogDirectory, "netengine.log");
    public string ShimLogFile(int pid) => Path.Combine(LogDirectory, $"shim-{pid}.log");
}
