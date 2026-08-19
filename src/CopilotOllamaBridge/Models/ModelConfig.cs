using CommunityToolkit.Mvvm.ComponentModel;

namespace CopilotOllamaBridge.Models;

public partial class ModelConfig : ObservableObject
{
    [ObservableProperty] private long id;
    [ObservableProperty] private long providerId;
    [ObservableProperty] private string publicName = "model-name";
    [ObservableProperty] private string upstreamName = "model-name";
    [ObservableProperty] private bool isEnabled = true;
    [ObservableProperty] private bool supportsTools;
    [ObservableProperty] private bool supportsVision;
    [ObservableProperty] private int contextLength = 1000000;
    [ObservableProperty] private int maxOutputTokens = 8192;
}
