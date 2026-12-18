using System;
using System.Windows.Media;
using NetEngine.Core.Models;

namespace NetEngine.App.ViewModels;

public sealed class LogEntryVm
{
    public LogEntry Entry { get; }
    public DateTimeOffset Time => Entry.Time;
    public LogLevel Level => Entry.Level;
    public string TimeText => Entry.Time.ToString("HH:mm:ss.fff");
    public string LevelLabel => Entry.LevelLabel;
    public string Source => Entry.Source;
    public string Message => Entry.Message;
    public string Exception => Entry.Exception ?? string.Empty;
    public Brush LevelBrush => Entry.Level switch
    {
        LogLevel.Debug => UiTheme.Muted,
        LogLevel.Warning => UiTheme.Amber,
        LogLevel.Error => UiTheme.Red,
        _ => UiTheme.Accent,
    };

    public LogEntryVm(LogEntry entry)
    {
        Entry = entry;
    }
}
