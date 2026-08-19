namespace CopilotOllamaBridge.Services;

public sealed class PortInUseException(string address, int port, Exception innerException)
    : Exception($"监听端口 {address}:{port} 已被其他程序占用，请关闭占用程序或修改监听端口。", innerException)
{
    public string Address { get; } = address;
    public int Port { get; } = port;
}
