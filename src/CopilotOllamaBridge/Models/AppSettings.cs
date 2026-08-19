namespace CopilotOllamaBridge.Models;

public sealed class AppSettings
{
    public string ListenAddress { get; set; } = "127.0.0.1";
    public int ListenPort { get; set; } = 11434;
    public string OutboundProxy { get; set; } = string.Empty;
    public bool AutoStart { get; set; }
    public bool StartMinimized { get; set; }
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
}
