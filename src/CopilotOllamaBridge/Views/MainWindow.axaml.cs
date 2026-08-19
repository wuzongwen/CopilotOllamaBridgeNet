using Avalonia.Controls;
using Avalonia.Platform;
using CopilotOllamaBridge.ViewModels;

namespace CopilotOllamaBridge.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel viewModel) viewModel.NotificationRequested += OnNotificationRequested;
    }

    private async void OnNotificationRequested(object? sender, (string Title, string Message) notification)
    {
        if (!IsVisible)
        {
            Show();
            WindowState = WindowState.Normal;
            Activate();
        }
        var dialog = new Window
        {
            Title = notification.Title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://CopilotOllamaBridge/Assets/avalonia-logo.ico")))
        };
        var closeButton = new Button
        {
            Content = new TextBlock
            {
                Text = "确定",
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
                TextAlignment = Avalonia.Media.TextAlignment.Center
            },
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Center,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
            MinWidth = 80
        };
        closeButton.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(24),
            Spacing = 18,
            Children =
            {
                new TextBlock { Text = notification.Message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                closeButton
            }
        };
        await dialog.ShowDialog(this);
    }

    private void RuntimeLogTextBox_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel { AutoScrollLogs: true } || sender is not TextBox textBox) return;
        textBox.CaretIndex = textBox.Text?.Length ?? 0;
    }
}
