using CommunityToolkit.Mvvm.ComponentModel;

namespace CopilotOllamaBridge.Models;

public partial class ProviderConfig : ObservableObject
{
    public const string OpenAiProtocol = "OpenAI Chat Completions API";
    public const string AnthropicProtocol = "Anthropic Messages API";
    public const string OpenAiExampleBaseUrl = "https://api.openai.com/v1";
    public const string AnthropicExampleBaseUrl = "https://api.anthropic.com/v1";

    [ObservableProperty] private long id;
    [ObservableProperty] private string name = "新接口";
    [ObservableProperty] private string protocol = OpenAiProtocol;
    [ObservableProperty] private string baseUrl = OpenAiExampleBaseUrl;
    [ObservableProperty] private string apiKey = string.Empty;
    [ObservableProperty] private bool isEnabled = true;

    partial void OnProtocolChanged(string value)
    {
        BaseUrl = IsAnthropicProtocol(value) ? AnthropicExampleBaseUrl : OpenAiExampleBaseUrl;
    }

    public static bool IsAnthropicProtocol(string value) =>
        value.Equals("Anthropic", StringComparison.OrdinalIgnoreCase) ||
        value.Equals(AnthropicProtocol, StringComparison.OrdinalIgnoreCase);

    public static bool IsOpenAiProtocol(string value) =>
        value.Equals("OpenAI", StringComparison.OrdinalIgnoreCase) ||
        value.Equals(OpenAiProtocol, StringComparison.OrdinalIgnoreCase);

    public static string NormalizeProtocol(string value) =>
        IsAnthropicProtocol(value) ? AnthropicProtocol : OpenAiProtocol;
}
