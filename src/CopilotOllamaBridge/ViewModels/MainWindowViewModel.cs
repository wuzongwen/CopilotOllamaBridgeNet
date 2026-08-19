using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CopilotOllamaBridge.Models;
using CopilotOllamaBridge.Services;

namespace CopilotOllamaBridge.ViewModels;

public partial class MainWindowViewModel(DatabaseService database, BridgeServer server, AutoStartService autoStart, AppLogService log) : ViewModelBase
{
    private CancellationTokenSource? _statusRestoreCancellation;
    public ObservableCollection<ProviderConfig> Providers { get; } = [];
    public ObservableCollection<ModelConfig> Models { get; } = [];
    public ObservableCollection<LogEntry> LogEntries { get; } = [];
    public IReadOnlyList<string> Protocols { get; } = [ProviderConfig.OpenAiProtocol, ProviderConfig.AnthropicProtocol];
    [ObservableProperty] private ProviderConfig? selectedProvider;
    [ObservableProperty] private ModelConfig? selectedModel;
    [ObservableProperty] private bool isModelEditorVisible;
    [ObservableProperty] private bool canDeleteSelectedModel;
    [ObservableProperty] private string listenAddress = "127.0.0.1";
    [ObservableProperty] private int listenPort = 11434;
    [ObservableProperty] private string outboundProxy = string.Empty;
    [ObservableProperty] private bool autoStartEnabled;
    [ObservableProperty] private bool startMinimized;
    [ObservableProperty] private string statusText = "正在初始化...";
    [ObservableProperty] private double statusFontSize = 14;
    [ObservableProperty] private bool autoScrollLogs = true;
    [ObservableProperty] private string logText = string.Empty;

    public string LogDirectory => log.LogDirectory;
    public event EventHandler<(string Title, string Message)>? NotificationRequested;

    public async Task<bool> InitializeAsync()
    {
        log.EntryWritten += OnLogEntryWritten;
        log.Info("程序", "正在初始化管理界面和配置数据库");
        await database.InitializeAsync();
        var settings = await database.GetSettingsAsync();
        ListenAddress = settings.ListenAddress;
        ListenPort = settings.ListenPort;
        OutboundProxy = settings.OutboundProxy;
        AutoStartEnabled = settings.AutoStart;
        StartMinimized = settings.StartMinimized;
        await ReloadProvidersAsync();
        try
        {
            await server.StartAsync();
            StatusText = $"服务运行中：http://{ListenAddress}:{ListenPort}";
            return true;
        }
        catch (PortInUseException exception)
        {
            log.Error("程序", "代理服务端口被占用", exception);
            ShowTemporaryStatus("代理服务端口被占用");
            NotificationRequested?.Invoke(this, ("端口被占用", "端口被占用，请修改端口后重新启动代理服务"));
            return false;
        }
        catch (Exception exception)
        {
            log.Error("程序", "代理服务启动失败", exception);
            var message = $"服务启动失败：{exception.Message}";
            ShowTemporaryStatus(message);
            NotificationRequested?.Invoke(this, ("服务启动失败", message));
            return false;
        }
    }

    partial void OnSelectedProviderChanged(ProviderConfig? value)
    {
        _ = ReloadModelsAsync(value?.Id);
    }

    partial void OnSelectedModelChanged(ModelConfig? value)
    {
        IsModelEditorVisible = value is not null;
        CanDeleteSelectedModel = value?.Id > 0;
    }

    [RelayCommand]
    private void AddProvider()
    {
        var existingDraft = Providers.FirstOrDefault(x => x.Id == 0);
        if (existingDraft is not null)
        {
            SelectedProvider = existingDraft;
            ShowTemporaryStatus("请先填写并保存当前新增接口");
            return;
        }
        var provider = new ProviderConfig
        {
            Name = "未保存的新接口",
            Protocol = ProviderConfig.OpenAiProtocol,
            BaseUrl = ProviderConfig.OpenAiExampleBaseUrl
        };
        Providers.Add(provider);
        SelectedProvider = provider;
        ShowTemporaryStatus("已新增接口草稿，请填写后保存");
    }

    [RelayCommand]
    private async Task SaveProviderAsync()
    {
        if (SelectedProvider is null) return;
        var error = ValidateProvider(SelectedProvider);
        if (error is not null)
        {
            ShowTemporaryStatus(error);
            log.Warning("校验", error);
            return;
        }
        try
        {
            await database.SaveProviderAsync(SelectedProvider);
            log.Info("配置", $"供应商已保存：名称={SelectedProvider.Name}，协议={SelectedProvider.Protocol}，启用={SelectedProvider.IsEnabled}");
            await ReloadProvidersAsync(SelectedProvider.Id);
            ShowTemporaryStatus("接口配置已保存");
        }
        catch (Exception exception)
        {
            log.Error("配置", "保存供应商失败", exception);
            ShowTemporaryStatus($"保存接口失败：{exception.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteProviderAsync()
    {
        if (SelectedProvider is null) return;
        if (SelectedProvider.Id == 0)
        {
            Providers.Remove(SelectedProvider);
            SelectedProvider = Providers.FirstOrDefault();
            ShowTemporaryStatus("未保存的接口已取消");
            return;
        }
        await database.DeleteProviderAsync(SelectedProvider.Id);
        log.Warning("配置", $"供应商已删除：名称={SelectedProvider.Name}");
        await ReloadProvidersAsync();
        ShowTemporaryStatus("接口及其模型已删除");
    }

    [RelayCommand]
    private void AddModel()
    {
        if (SelectedProvider is null) return;
        if (SelectedProvider.Id == 0)
        {
            ShowTemporaryStatus("请先保存当前接口，再为它添加模型");
            NotificationRequested?.Invoke(this, ("请先保存接口", "当前接口尚未保存。请先填写接口信息并点击“保存接口”，保存成功后再添加模型。"));
            return;
        }
        var existingDraft = Models.FirstOrDefault(x => x.Id == 0);
        if (existingDraft is not null)
        {
            SelectedModel = existingDraft;
            ShowTemporaryStatus("请先填写并保存当前新增模型");
            return;
        }
        var model = new ModelConfig { ProviderId = SelectedProvider.Id, PublicName = string.Empty, UpstreamName = string.Empty };
        Models.Add(model);
        SelectedModel = model;
        log.Info("配置", $"已为供应商 {SelectedProvider.Name} 创建新模型草稿");
        ShowTemporaryStatus("已新增模型，请填写后保存");
    }

    [RelayCommand]
    private async Task SaveModelAsync()
    {
        if (SelectedModel is null || SelectedProvider is null) return;
        var error = ValidateModel(SelectedModel);
        if (error is not null)
        {
            ShowTemporaryStatus(error);
            log.Warning("校验", error);
            return;
        }
        SelectedModel.ProviderId = SelectedProvider.Id;
        try
        {
            await database.SaveModelAsync(SelectedModel);
            log.Info("配置", $"模型已保存：供应商={SelectedProvider.Name}，公开模型={SelectedModel.PublicName}，上游模型={SelectedModel.UpstreamName}，启用={SelectedModel.IsEnabled}，工具调用={SelectedModel.SupportsTools}，视觉={SelectedModel.SupportsVision}，上下文={SelectedModel.ContextLength}，最大输出={SelectedModel.MaxOutputTokens}");
            await ReloadModelsAsync(SelectedProvider.Id);
            ShowTemporaryStatus("模型配置已保存");
        }
        catch (Exception exception)
        {
            log.Error("配置", "保存模型失败", exception);
            ShowTemporaryStatus($"保存模型失败：{exception.Message}");
        }
    }

    [RelayCommand]
    private async Task DeleteModelAsync()
    {
        if (SelectedModel is null) return;
        if (SelectedModel.Id == 0)
        {
            Models.Remove(SelectedModel);
            log.Info("配置", "已取消未保存的模型草稿");
            SelectedModel = Models.FirstOrDefault();
            ShowTemporaryStatus("未保存的模型已取消");
            return;
        }
        await database.DeleteModelAsync(SelectedModel.Id);
        log.Warning("配置", $"模型已删除：公开模型={SelectedModel.PublicName}");
        await ReloadModelsAsync(SelectedProvider?.Id);
        ShowTemporaryStatus("模型已删除");
    }

    [RelayCommand]
    private async Task SaveSettingsAsync()
    {
        var error = ValidateSettings();
        if (error is not null)
        {
            ShowTemporaryStatus(error);
            log.Warning("校验", error);
            return;
        }
        var settings = await database.GetSettingsAsync();
        settings.ListenAddress = ListenAddress.Trim();
        settings.ListenPort = ListenPort;
        settings.OutboundProxy = OutboundProxy.Trim();
        settings.AutoStart = AutoStartEnabled;
        settings.StartMinimized = StartMinimized;
        await database.SaveSettingsAsync(settings);
        autoStart.SetEnabled(AutoStartEnabled);
        log.Info("设置", $"设置已保存：监听地址={ListenAddress.Trim()}，监听端口={ListenPort}，开机启动={AutoStartEnabled}，启动后最小化={StartMinimized}");
        ShowTemporaryStatus(server.IsRunning ? "设置已保存，重启代理服务后生效" : "设置已保存，请启动代理服务使设置生效");
    }

    [RelayCommand]
    private async Task RestartProxyAsync()
    {
        var error = ValidateSettings();
        if (error is not null)
        {
            ShowTemporaryStatus(error);
            log.Warning("校验", error);
            return;
        }
        try
        {
            var settings = await database.GetSettingsAsync();
            settings.ListenAddress = ListenAddress.Trim();
            settings.ListenPort = ListenPort;
            settings.OutboundProxy = OutboundProxy.Trim();
            await database.SaveSettingsAsync(settings);
            await server.RestartAsync();
            ShowTemporaryStatus("代理服务已重启");
        }
        catch (PortInUseException exception)
        {
            log.Error("代理服务", "重启代理服务时端口被占用", exception);
            ShowTemporaryStatus("代理服务端口被占用");
            NotificationRequested?.Invoke(this, ("端口被占用", "端口被占用，请修改端口后重新启动代理服务"));
        }
        catch (Exception exception)
        {
            log.Error("代理服务", "重启代理服务失败", exception);
            var message = $"代理服务重启失败：{exception.Message}";
            ShowTemporaryStatus(message);
            NotificationRequested?.Invoke(this, ("服务启动失败", message));
        }
    }

    private async Task ReloadProvidersAsync(long? selectedId = null)
    {
        Providers.Clear();
        foreach (var provider in await database.GetProvidersAsync()) Providers.Add(provider);
        SelectedProvider = Providers.FirstOrDefault(x => x.Id == selectedId) ?? Providers.FirstOrDefault();
        if (SelectedProvider is null) Models.Clear();
    }

    private async Task ReloadModelsAsync(long? providerId, long? selectedId = null)
    {
        Models.Clear();
        SelectedModel = null;
        if (providerId is null or 0) return;
        foreach (var model in await database.GetModelsAsync(providerId)) Models.Add(model);
        if (selectedId is not null) SelectedModel = Models.FirstOrDefault(x => x.Id == selectedId);
    }

    private void ShowTemporaryStatus(string message)
    {
        _statusRestoreCancellation?.Cancel();
        _statusRestoreCancellation?.Dispose();
        _statusRestoreCancellation = new CancellationTokenSource();
        StatusText = message;
        StatusFontSize = 20;
        _ = RestoreServiceStatusAsync(_statusRestoreCancellation.Token);
    }

    private async Task RestoreServiceStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
            StatusText = server.IsRunning
                ? $"服务运行中：http://{ListenAddress}:{ListenPort}"
                : "代理服务未运行";
            StatusFontSize = 14;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void OnLogEntryWritten(object? sender, LogEntry entry)
    {
        Dispatcher.UIThread.Post(() =>
        {
            LogEntries.Add(entry);
            while (LogEntries.Count > 2000) LogEntries.RemoveAt(0);
            LogText = string.Join(Environment.NewLine, LogEntries.Select(x => x.DisplayText));
        });
    }

    [RelayCommand]
    private void ClearLogs()
    {
        LogEntries.Clear();
        LogText = string.Empty;
        log.Info("日志", "已清空界面日志，文件日志不受影响");
    }

    [RelayCommand]
    private void OpenLogDirectory()
    {
        if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", LogDirectory) { UseShellExecute = true });
    }

    private static string? ValidateProvider(ProviderConfig provider)
    {
        if (string.IsNullOrWhiteSpace(provider.Name)) return "接口名称不能为空";
        if (string.IsNullOrWhiteSpace(provider.Protocol)) return "接口协议不能为空";
        if (string.IsNullOrWhiteSpace(provider.BaseUrl)) return "接口基础地址不能为空";
        if (!Uri.TryCreate(provider.BaseUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "接口基础地址必须是有效的 HTTP 或 HTTPS 地址";
        if (string.IsNullOrWhiteSpace(provider.ApiKey)) return "API Key 不能为空";
        return null;
    }

    private static string? ValidateModel(ModelConfig model)
    {
        if (string.IsNullOrWhiteSpace(model.PublicName)) return "公开模型名不能为空";
        if (string.IsNullOrWhiteSpace(model.UpstreamName)) return "上游实际模型名不能为空";
        if (model.ContextLength < 1024) return "上下文大小必须大于或等于 1024";
        if (model.MaxOutputTokens < 1) return "最大输出 Token 数必须大于 0";
        if (model.MaxOutputTokens >= model.ContextLength) return "最大输出 Token 数必须小于上下文大小";
        return null;
    }

    private string? ValidateSettings()
    {
        if (string.IsNullOrWhiteSpace(ListenAddress)) return "监听地址不能为空";
        if (ListenPort is < 1 or > 65535) return "监听端口必须在 1 到 65535 之间";
        if (!string.IsNullOrWhiteSpace(OutboundProxy) && (!Uri.TryCreate(OutboundProxy.Trim(), UriKind.Absolute, out var proxyUri) || proxyUri.Scheme is not ("http" or "https" or "socks5" or "socks5h"))) return "上游代理地址格式无效";
        return null;
    }
}
