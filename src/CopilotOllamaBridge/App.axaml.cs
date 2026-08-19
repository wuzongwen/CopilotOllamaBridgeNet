using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Core;
using Avalonia.Data.Core.Plugins;
using System.Linq;
using Avalonia.Markup.Xaml;
using CopilotOllamaBridge.Models;
using CopilotOllamaBridge.Services;
using CopilotOllamaBridge.ViewModels;
using CopilotOllamaBridge.Views;

namespace CopilotOllamaBridge;

public partial class App : Application
{
    private readonly DatabaseService _database = new();
    private readonly AppLogService _log = new();
    private MainWindow? _mainWindow;
    private BridgeServer? _server;
    private UpstreamService? _upstream;
    private bool _isExiting;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _log.Info("程序", $"程序启动，版本={typeof(App).Assembly.GetName().Version}");
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            _database.InitializeAsync().GetAwaiter().GetResult();
            var startupSettings = _database.GetSettingsAsync().GetAwaiter().GetResult();
            var startMinimized = startupSettings.StartMinimized || Environment.GetCommandLineArgs().Contains("--minimized");
            _upstream = new UpstreamService(_database, _log);
            _server = new BridgeServer(_database, _upstream, _log);
            var viewModel = new MainWindowViewModel(_database, _server, new AutoStartService(), _log);
            _mainWindow = new MainWindow
            {
                DataContext = viewModel,
            };
            RestoreWindowPlacement(_mainWindow, startupSettings);
            if (!startMinimized) desktop.MainWindow = _mainWindow;
            _mainWindow.Closing += async (_, args) =>
            {
                if (!_isExiting)
                {
                    args.Cancel = true;
                    await SaveWindowPlacementAsync();
                    _mainWindow.Hide();
                    _log.Info("程序", "主窗口已隐藏到系统托盘");
                }
            };
            if (startMinimized) _log.Info("程序", "启动设置要求直接驻留系统托盘，不创建初始可见窗口");
            desktop.Startup += (_, _) => _ = InitializeAsync(viewModel, startMinimized);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeAsync(MainWindowViewModel viewModel, bool startMinimized)
    {
        try
        {
            var serviceStarted = await viewModel.InitializeAsync();
            if (startMinimized && serviceStarted)
            {
                _mainWindow?.Hide();
                _log.Info("程序", "程序已按设置最小化到系统托盘");
            }
            else if (startMinimized && !serviceStarted)
            {
                ShowMainWindow();
            }
        }
        catch (Exception exception)
        {
            _log.Error("程序", "初始化失败", exception);
        }
    }

    private void TrayIcon_OnClicked(object? sender, EventArgs e) => ShowMainWindow();
    private void ShowWindow_OnClick(object? sender, EventArgs e) => ShowMainWindow();

    private void ShowMainWindow()
    {
        if (_mainWindow is null) return;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && desktop.MainWindow is null) desktop.MainWindow = _mainWindow;
        _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized) _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        _log.Info("程序", "已显示主窗口");
    }

    private async void Exit_OnClick(object? sender, EventArgs e)
    {
        _isExiting = true;
        _log.Info("程序", "正在退出程序");
        await SaveWindowPlacementAsync();
        if (_server is not null) await _server.StopAsync();
        _upstream?.Dispose();
        _log.Info("程序", "程序退出完成");
        _log.Dispose();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }

    private static void RestoreWindowPlacement(Window window, AppSettings settings)
    {
        if (settings.WindowX is not int savedX ||
            settings.WindowY is not int savedY ||
            settings.WindowWidth is not double savedWidth ||
            settings.WindowHeight is not double savedHeight)
        {
            return;
        }
        var screens = window.Screens.All;
        if (screens.Count == 0) return;
        var savedBounds = new PixelRect(savedX, savedY, (int)Math.Ceiling(savedWidth), (int)Math.Ceiling(savedHeight));
        var screen = screens
            .Select(x => new { Screen = x, Area = GetIntersectionArea(savedBounds, x.WorkingArea) })
            .OrderByDescending(x => x.Area)
            .FirstOrDefault(x => x.Area > 0)?.Screen ?? window.Screens.Primary ?? screens[0];
        var workArea = screen.WorkingArea;
        var width = Math.Clamp(savedWidth, window.MinWidth, workArea.Width / screen.Scaling);
        var height = Math.Clamp(savedHeight, window.MinHeight, workArea.Height / screen.Scaling);
        var pixelWidth = (int)Math.Ceiling(width * screen.Scaling);
        var pixelHeight = (int)Math.Ceiling(height * screen.Scaling);
        var maxX = Math.Max(workArea.X, workArea.Right - pixelWidth);
        var maxY = Math.Max(workArea.Y, workArea.Bottom - pixelHeight);
        window.Width = width;
        window.Height = height;
        window.Position = new PixelPoint(Math.Clamp(savedX, workArea.X, maxX), Math.Clamp(savedY, workArea.Y, maxY));
        if (settings.WindowMaximized) window.Opened += (_, _) => window.WindowState = WindowState.Maximized;
    }

    private async Task SaveWindowPlacementAsync()
    {
        if (_mainWindow is null) return;
        var settings = await _database.GetSettingsAsync();
        settings.WindowMaximized = _mainWindow.WindowState == WindowState.Maximized;
        if (_mainWindow.WindowState == WindowState.Normal)
        {
            settings.WindowX = _mainWindow.Position.X;
            settings.WindowY = _mainWindow.Position.Y;
            settings.WindowWidth = _mainWindow.Bounds.Width;
            settings.WindowHeight = _mainWindow.Bounds.Height;
        }
        await _database.SaveSettingsAsync(settings);
    }

    private static long GetIntersectionArea(PixelRect left, PixelRect right)
    {
        var width = Math.Max(0, Math.Min(left.Right, right.Right) - Math.Max(left.X, right.X));
        var height = Math.Max(0, Math.Min(left.Bottom, right.Bottom) - Math.Max(left.Y, right.Y));
        return (long)width * height;
    }
}
