namespace CopilotOllamaBridge.Models;

public sealed record LogEntry(DateTimeOffset Timestamp, string Level, string Category, string Message)
{
    public string DisplayText => $"{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level}] [{Category}] {Message}";
}
