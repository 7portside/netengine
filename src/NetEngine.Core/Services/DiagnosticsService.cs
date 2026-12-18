using System.IO.Compression;
using System.Text;
using System.Text.Json;
using NetEngine.Core.Models;

namespace NetEngine.Core.Services;

/// <summary>Creates a local diagnostics archive (nothing is uploaded anywhere).</summary>
public static class DiagnosticsService
{
    public static string CreateReport(AppPaths paths, IReadOnlyList<AdapterInfo> adapters, string appVersion)
    {
        paths.EnsureDirectories();
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var zipPath = Path.Combine(paths.DiagnosticsDirectory, $"netengine-report-{stamp}.zip");
        var staging = Path.Combine(paths.RuntimeDirectory, $"diag-{stamp}");
        Directory.CreateDirectory(staging);

        try
        {
            var jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            };

            File.WriteAllText(Path.Combine(staging, "adapters.json"), JsonSerializer.Serialize(adapters, jsonOptions), Encoding.UTF8);
            File.WriteAllText(Path.Combine(staging, "environment.txt"), BuildEnvironmentText(appVersion, adapters), Encoding.UTF8);

            foreach (var name in new[] { "settings.json", "rules.json" })
            {
                var source = Path.Combine(paths.DataDirectory, name);
                if (File.Exists(source))
                {
                    File.Copy(source, Path.Combine(staging, name), overwrite: true);
                }
            }

            if (Directory.Exists(paths.LogDirectory))
            {
                foreach (var log in Directory.EnumerateFiles(paths.LogDirectory, "*.log*"))
                {
                    var info = new FileInfo(log);
                    if (info.Length <= 4 * 1024 * 1024)
                    {
                        File.Copy(log, Path.Combine(staging, info.Name), overwrite: true);
                    }
                }
            }

            if (File.Exists(zipPath))
            {
                File.Delete(zipPath);
            }

            ZipFile.CreateFromDirectory(staging, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
            return zipPath;
        }
        finally
        {
            try
            {
                Directory.Delete(staging, recursive: true);
            }
            catch
            {
                // Staging cleanup is best effort.
            }
        }
    }

    private static string BuildEnvironmentText(string appVersion, IReadOnlyList<AdapterInfo> adapters)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"NetEngine {appVersion}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"64-bit OS: {Environment.Is64BitOperatingSystem}, 64-bit process: {Environment.Is64BitProcess}");
        sb.AppendLine($"User: {Environment.UserName}, Machine: {Environment.MachineName}");
        sb.AppendLine($".NET: {Environment.Version}");
        sb.AppendLine($"Date: {DateTimeOffset.Now:O}");
        sb.AppendLine();
        sb.AppendLine("Adapters:");
        foreach (var a in adapters)
        {
            sb.AppendLine($"- {a.Name} | {a.Kind}{(a.IsVpn ? " (VPN)" : string.Empty)} | up={a.IsUp} eligible={a.IsEligible} available={a.IsAvailable} default={a.IsSystemDefault} | IPv4={string.Join(",", a.IPv4Addresses)} IPv6={string.Join(",", a.IPv6Addresses)} | GW={string.Join(",", a.Gateways)} | if={a.IfIndexV4}/{a.IfIndexV6} | probe4={a.ProbeV4} probe6={a.ProbeV6} | {a.StatusReason}");
        }

        return sb.ToString();
    }
}
