namespace NetEngine.Core.Routing;

/// <summary>
/// Processes that must never be attached by the catch-all "all other apps" route even when
/// they happen to run as the current user (Windows shell, critical system components, helpers
/// that never make user network requests).
/// </summary>
public static class DefaultProcessFilter
{
    private static readonly HashSet<string> ExcludedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        // Critical system processes
        "System",
        "Idle",
        "Registry",
        "MemCompression",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "services.exe",
        "lsass.exe",
        "winlogon.exe",
        "dwm.exe",
        "fontdrvhost.exe",
        "spoolsv.exe",
        "sihost.exe",
        "taskhostw.exe",
        "ctfmon.exe",
        "SecurityHealthService.exe",
        "SecurityHealthSystray.exe",
        "smartscreen.exe",
        "smss.exe",
        "MsMpEng.exe",
        "NisSrv.exe",

        // Windows shell and UI helpers without user network traffic
        "explorer.exe",
        "conhost.exe",
        "RuntimeBroker.exe",
        "dllhost.exe",
        "ApplicationFrameHost.exe",
        "SearchHost.exe",
        "SearchApp.exe",
        "StartMenuExperienceHost.exe",
        "ShellExperienceHost.exe",
        "TextInputHost.exe",
        "LockApp.exe",
        "OpenWith.exe",
        "UserSettingsExperienceHost.exe",
        "Widgets.exe",
        "WidgetService.exe",
    };

    public static bool IsExcludedProcessName(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            return true;
        }

        return ExcludedNames.Contains(processName);
    }
}
