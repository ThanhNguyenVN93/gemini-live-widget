using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using GeminiLiveWidget.Models;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

/// <summary>One row of the usage dashboard (today or a past day).</summary>
public sealed record UsageDashboardRow(
    string Date,
    long TotalTokens,
    double Minutes,
    decimal CostUsd,
    double BarFraction,
    bool IsToday);

/// <summary>
/// Compact dark window listing today's usage plus up to 14 past days with a proportional token bar,
/// active minutes and an estimated cost (<see cref="UsageTrackerService.EstimateCostUsd"/>).
/// </summary>
public partial class UsageDashboardWindow : Window
{
    public const int MaxHistoryDays = 14;

    private const double BarMaxWidth = 170;
    private const double RowHeight = 24;

    /// <summary>Frozen brushes, kept in a nested class so pure helpers like <see cref="BuildRows"/> never touch WPF objects.</summary>
    private static class Palette
    {
        public static readonly SolidColorBrush TodayBar = Freeze(System.Windows.Media.Color.FromRgb(0x38, 0xBD, 0xF8));
        public static readonly SolidColorBrush PastBar = Freeze(System.Windows.Media.Color.FromRgb(0x63, 0x66, 0xF1));
        public static readonly SolidColorBrush Muted = Freeze(System.Windows.Media.Color.FromRgb(0x94, 0xA3, 0xB8));
        public static readonly SolidColorBrush Text = Freeze(System.Windows.Media.Color.FromRgb(0xE2, 0xE8, 0xF0));

        private static SolidColorBrush Freeze(System.Windows.Media.Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    private readonly UsageTrackerService _usageTracker;

    public UsageDashboardWindow(UsageTrackerService usageTracker)
    {
        InitializeComponent();
        _usageTracker = usageTracker;

        Title = LocalizationService.Get("UsageDashboardTitle");
        HeaderDate.Text = LocalizationService.Get("UsageColDate");
        HeaderTokens.Text = LocalizationService.Get("UsageColTokens");
        HeaderMinutes.Text = LocalizationService.Get("UsageColMinutes");
        HeaderCost.Text = LocalizationService.Get("UsageColCost");

        Render(_usageTracker.GetSnapshot());
        _usageTracker.UsageUpdated += OnUsageUpdated;
    }

    /// <summary>
    /// Builds dashboard rows: today first, then up to <paramref name="maxDays"/> past days (newest first).
    /// Bar fractions are relative to the busiest day shown (0 when nothing was used).
    /// </summary>
    public static IReadOnlyList<UsageDashboardRow> BuildRows(UsageStats snapshot, int maxDays = MaxHistoryDays)
    {
        var raw = new List<(string Date, long Prompt, long Response, long Total, int Seconds, bool IsToday)>
        {
            (snapshot.Date, snapshot.PromptTokens, snapshot.ResponseTokens, snapshot.TotalTokens, snapshot.TotalSeconds, true)
        };

        raw.AddRange((snapshot.DailyHistory ?? new List<DailyUsageEntry>())
            .Where(d => !string.Equals(d.Date, snapshot.Date, StringComparison.Ordinal))
            .OrderByDescending(d => d.Date, StringComparer.Ordinal)
            .Take(Math.Max(0, maxDays))
            .Select(d => (d.Date, d.PromptTokens, d.ResponseTokens, d.TotalTokens, d.TotalSeconds, false)));

        var maxTokens = raw.Max(r => r.Total);
        return raw
            .Select(r => new UsageDashboardRow(
                r.Date,
                r.Total,
                Math.Round(r.Seconds / 60.0, 1),
                UsageTrackerService.EstimateCostUsd(r.Prompt, r.Response),
                maxTokens > 0 ? Math.Clamp((double)r.Total / maxTokens, 0, 1) : 0,
                r.IsToday))
            .ToList();
    }

    private void OnUsageUpdated(UsageStats stats) =>
        Dispatcher.BeginInvoke(new Action(() => Render(stats)));

    private void Render(UsageStats snapshot)
    {
        var rows = BuildRows(snapshot);
        var totalTokens = rows.Sum(r => r.TotalTokens);
        var totalMinutes = rows.Sum(r => r.Minutes);
        var totalCost = rows.Sum(r => r.CostUsd);

        TotalText.Text = totalTokens == 0 && totalMinutes <= 0
            ? LocalizationService.Get("UsageDashboardEmpty")
            : LocalizationService.Get("UsageDashboardTotal",
                totalTokens.ToString("N0", CultureInfo.CurrentCulture),
                totalMinutes.ToString("0.#", CultureInfo.CurrentCulture),
                totalCost);

        RowsPanel.Children.Clear();
        foreach (var row in rows)
        {
            RowsPanel.Children.Add(BuildRowElement(row));
        }
    }

    private static Grid BuildRowElement(UsageDashboardRow row)
    {
        var grid = new Grid { Height = RowHeight };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });

        var dateText = new TextBlock
        {
            Text = row.IsToday ? $"{row.Date} ★" : row.Date,
            ToolTip = row.IsToday ? LocalizationService.Get("UsageTodayLabel") : null,
            Foreground = row.IsToday ? Palette.TodayBar : Palette.Text,
            FontWeight = row.IsToday ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = System.Windows.VerticalAlignment.Center,
            FontSize = 12
        };
        Grid.SetColumn(dateText, 0);
        grid.Children.Add(dateText);

        var barCell = new StackPanel
        {
            Orientation = System.Windows.Controls.Orientation.Horizontal,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        barCell.Children.Add(new Border
        {
            Width = Math.Max(row.TotalTokens > 0 ? 2 : 0, BarMaxWidth * row.BarFraction),
            Height = 10,
            CornerRadius = new CornerRadius(3),
            Background = row.IsToday ? Palette.TodayBar : Palette.PastBar,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        });
        barCell.Children.Add(new TextBlock
        {
            Text = row.TotalTokens.ToString("N0", CultureInfo.CurrentCulture),
            Margin = new Thickness(6, 0, 0, 0),
            Foreground = Palette.Muted,
            FontSize = 11,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        });
        Grid.SetColumn(barCell, 1);
        grid.Children.Add(barCell);

        var minutesText = new TextBlock
        {
            Text = row.Minutes.ToString("0.#", CultureInfo.CurrentCulture),
            Foreground = Palette.Text,
            FontSize = 12,
            TextAlignment = System.Windows.TextAlignment.Right,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        Grid.SetColumn(minutesText, 2);
        grid.Children.Add(minutesText);

        var costText = new TextBlock
        {
            Text = "$" + row.CostUsd.ToString("F4", CultureInfo.InvariantCulture),
            Foreground = Palette.Text,
            FontSize = 12,
            TextAlignment = System.Windows.TextAlignment.Right,
            VerticalAlignment = System.Windows.VerticalAlignment.Center
        };
        Grid.SetColumn(costText, 3);
        grid.Children.Add(costText);

        return grid;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _usageTracker.UsageUpdated -= OnUsageUpdated;
        base.OnClosed(e);
    }
}
