using System.Text;
using CopilotOllamaBridge.Models;

namespace CopilotOllamaBridge.Services;

public sealed class AppLogService : IDisposable
{
    private readonly Lock _sync = new();
    private readonly string _logDirectory;
    private bool _disposed;

    public AppLogService()
    {
        _logDirectory = Path.Combine(AppContext.BaseDirectory, "logs");
        Directory.CreateDirectory(_logDirectory);
    }

    public string LogDirectory => _logDirectory;
    public event EventHandler<LogEntry>? EntryWritten;

    public void Info(string category, string message) => Write("INFO", category, message);
    public void Warning(string category, string message) => Write("WARN", category, message);
    public void Error(string category, string message, Exception? exception = null)
    {
        var detail = exception is null ? message : $"{message} | {exception.GetType().Name}: {exception.Message}";
        Write("ERROR", category, detail);
    }

    private void Write(string level, string category, string message)
    {
        if (_disposed) return;
        var entry = new LogEntry(DateTimeOffset.Now, level, category, Normalize(message));
        var path = Path.Combine(_logDirectory, $"{entry.Timestamp:yyyyMMddHH}.log");
        lock (_sync)
        {
            File.AppendAllText(path, entry.DisplayText + Environment.NewLine, new UTF8Encoding(false));
        }
        EntryWritten?.Invoke(this, entry);
    }

    private static string Normalize(string value) => value.Replace("\r", " ").Replace("\n", " ");
    public void Dispose() => _disposed = true;
}
