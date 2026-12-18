using System.Text.Json;
using System.Text.Json.Serialization;
using NetEngine.Core.Models;

namespace NetEngine.Core.Services;

/// <summary>Loads and saves settings.json and rules.json with atomic writes and a backup of corrupt files.</summary>
public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly AppPaths _paths;
    private readonly LogService _log;

    public ConfigStore(AppPaths paths, LogService log)
    {
        _paths = paths;
        _log = log;
    }

    public AppSettings LoadSettings()
    {
        var settings = LoadJson(_paths.SettingsFile, () => new AppSettings()) ?? new AppSettings();
        settings.Normalize();
        return settings;
    }

    public List<AppRule> LoadRules()
    {
        var rules = LoadJson(_paths.RulesFile, () => new List<AppRule>()) ?? new List<AppRule>();
        var valid = new List<AppRule>();
        foreach (var rule in rules)
        {
            if (rule is null)
            {
                continue;
            }

            try
            {
                rule.Normalize();
                valid.Add(rule);
            }
            catch (Exception ex)
            {
                _log.Warn("config", $"Правило пропущено при загрузке: {ex.Message}");
            }
        }

        return valid;
    }

    public void SaveSettings(AppSettings settings)
    {
        settings.Normalize();
        SaveJsonAtomic(_paths.SettingsFile, settings);
    }

    public void SaveRules(IReadOnlyList<AppRule> rules)
    {
        SaveJsonAtomic(_paths.RulesFile, rules);
    }

    private T? LoadJson<T>(string path, Func<T> factory) where T : class
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch (Exception ex)
        {
            var backup = $"{path}.broken-{DateTime.Now:yyyyMMdd-HHmmss}";
            try
            {
                File.Copy(path, backup, overwrite: true);
            }
            catch
            {
                // Ignore backup failures; the original is still untouched.
            }

            _log.Error("config", $"Не удалось прочитать {Path.GetFileName(path)}. Создан файл {Path.GetFileName(backup)}. Используются значения по умолчанию.", ex);
            return null;
        }
    }

    private static void SaveJsonAtomic<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        var json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(tmp, json, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, path, overwrite: true);
    }
}
