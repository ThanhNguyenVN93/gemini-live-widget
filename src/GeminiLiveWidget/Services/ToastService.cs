using GeminiLiveWidget.Views;

namespace GeminiLiveWidget.Services;

/// <summary>
/// Shows non-blocking toast notifications (bottom-right of the work area) instead of modal message boxes.
/// Safe to call from any thread.
/// </summary>
public static class ToastService
{
    private const double StackSpacing = 6;
    private static readonly List<ToastWindow> OpenToasts = [];

    public static void Show(string title, string message, int durationMs = 5000)
    {
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.HasShutdownStarted)
        {
            return;
        }

        dispatcher.BeginInvoke(() => ShowCore(title, message, durationMs));
    }

    private static void ShowCore(string title, string message, int durationMs)
    {
        try
        {
            // Stack above toasts that are still visible so they don't overlap.
            var offset = OpenToasts.Sum(t => (t.ActualHeight > 0 ? t.ActualHeight : 76) + StackSpacing);
            var toast = new ToastWindow(title, message, durationMs, offset);
            toast.Closed += (_, _) => OpenToasts.Remove(toast);
            OpenToasts.Add(toast);
            toast.Show();
        }
        catch (Exception ex)
        {
            DiagnosticsService.Log("Toast", ex.Message);
        }
    }
}
