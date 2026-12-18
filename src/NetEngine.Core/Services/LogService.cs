using System.Collections.Concurrent;
using System.Text;
using NetEngine.Core.Models;

namespace NetEngine.Core.Services;

/// <summary>Thread-safe logger with an in-memory ring buffer for the UI and a simple size-based rolling file.</summary>
public sealed class LogService : IDisposable
{
    private const long MaxLogBytes = 2 * 1024 * 1024;
    private readonly AppPaths _paths;
    private readonly ConcurrentQueue<LogEntry> _recent = new();
    private readonly object _fileLock = new();
    private readonly int _maxRecent;
    private bool _fileFailureLogged;

    public event Action<LogEntry>? EntryAdded;

    public LogService(AppPaths paths, int maxRecent = 1500)
    {
        _paths = paths;
        _maxRecent = maxRecent;
    }

    public IReadOnlyList<LogEntry> Recent => _recent.ToArray();

    public void Debug(string source, string message) => Write(LogLevel.Debug, source, message);
    public void Info(string source, string message) => Write(LogLevel.Info, source, message);
    public void Warn(string source, string message) => Write(LogLevel.Warning, source, message);
    public void Error(string source, string message, Exception? ex = null) => Write(LogLevel.Error, source, message, ex);

    public void Write(LogLevel level, string source, string message, Exception? ex = null)
    {
        var entry = new LogEntry
        {
            Time = DateTimeOffset.Now,
            Level = level,
            Source = source,
            Message = message,
            Exception = ex?.ToString(),
        };

        _recent.Enqueue(entry);
        while (_recent.Count > _maxRecent && _recent.TryDequeue(out _))
        {
        }

        try
        {
            WriteToFile(entry);
        }
        catch (Exception fileEx) when (!_fileFailureLogged)
        {
            _fileFailureLogged = true;
            System.Diagnostics.Debug.WriteLine($"NetEngine log file error: {fileEx.Message}");
        }

        try
        {
            EntryAdded?.Invoke(entry);
        }
        catch
        {
            // A broken UI subscriber must never take the engine down.
        }
    }

    private void WriteToFile(LogEntry entry)
    {
        lock (_fileLock)
        {
            var file = _paths.LogFile;
            var info = new FileInfo(file);
            if (info.Exists && info.Length > MaxLogBytes)
            {
                var old = file + ".old";
                File.Delete(old);
                File.Move(file, old);
            }

            var sb = new StringBuilder();
            sb.Append(entry.Time.ToString("yyyy-MM-dd HH:mm:ss.fff"));
            sb.Append(" [").Append(entry.LevelLabel.PadRight(5)).Append("] ");
            sb.Append('(').Append(entry.Source).Append(") ");
            sb.AppendLine(entry.Message);
            if (!string.IsNullOrEmpty(entry.Exception))
            {
                sb.AppendLine(entry.Exception);
            }

            File.AppendAllText(file, sb.ToString(), Encoding.UTF8);
        }
    }

    public void Dispose()
    {
        // Nothing unmanaged is held; kept for symmetry.
    }
}
