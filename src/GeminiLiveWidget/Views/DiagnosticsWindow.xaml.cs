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
        Refresh();
        DiagnosticsService.LogUpdated += OnLogUpdated;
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
        base.OnClosed(e);
    }
}
