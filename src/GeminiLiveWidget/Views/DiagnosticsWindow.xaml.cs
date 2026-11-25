using System.Windows;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

public partial class DiagnosticsWindow : Window
{
    public DiagnosticsWindow()
    {
        InitializeComponent();
        Title = LocalizationService.Get("DiagnosticsTitle");
        ClearButton.Content = LocalizationService.Get("BtnClearTranscript");
        HealthCheckButton.Content = "🩺 " + LocalizationService.Get("BtnRunHealthCheck");
        Refresh();
        DiagnosticsService.LogUpdated += OnLogUpdated;
    }

    private readonly CancellationTokenSource _closingCts = new();

    private async void OnHealthCheckClick(object sender, RoutedEventArgs e)
    {
        HealthCheckButton.IsEnabled = false;
        try
        {
            var settings = new SettingsStore().Load();
            var apiKey = SettingsStore.DecryptApiKey(settings.EncryptedApiKey);
            await HealthCheckService.RunAsync(apiKey, _closingCts.Token);
        }
        catch (OperationCanceledException)
        {
            // Window closed while the check was running.
        }
        catch (Exception ex)
        {
            DiagnosticsService.Log("Health", $"Health check failed: {ex.GetType().Name}");
        }
        finally
        {
            if (!_closingCts.IsCancellationRequested)
            {
                HealthCheckButton.IsEnabled = true;
                Refresh();
            }
        }
    }

    private void OnLogUpdated() => Dispatcher.BeginInvoke(Refresh);

    private void Refresh()
    {
        LogBox.Text = DiagnosticsService.GetAllText();
        LogBox.ScrollToEnd();
    }

    private void OnClearClick(object sender, RoutedEventArgs e) => DiagnosticsService.Clear();

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(LogBox.Text))
        {
            System.Windows.Clipboard.SetText(LogBox.Text);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        DiagnosticsService.LogUpdated -= OnLogUpdated;
        _closingCts.Cancel();
        _closingCts.Dispose();
        base.OnClosed(e);
    }
}
