using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using GeminiLiveWidget.Services;

namespace GeminiLiveWidget.Views;

public partial class HistoryWindow : Window
{
    private readonly HistoryService _historyService;
    private readonly List<string> _allFiles = new();

    public HistoryWindow(HistoryService historyService)
    {
        InitializeComponent();
        _historyService = historyService;

        Title = LocalizationService.Get("HistoryTitle");
        DeleteButton.Content = LocalizationService.Get("BtnDelete");
        SearchBox.ToolTip = LocalizationService.Get("HistorySearchPlaceholder");

        LoadFiles();
    }

    private void LoadFiles()
    {
        _allFiles.Clear();
        _allFiles.AddRange(_historyService.ListRecentFiles(100));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var query = SearchBox.Text?.Trim() ?? string.Empty;
        FilesList.Items.Clear();

        foreach (var path in _allFiles)
        {
            var name = Path.GetFileName(path);
            if (!string.IsNullOrEmpty(query))
            {
                var matchesName = name.Contains(query, StringComparison.OrdinalIgnoreCase);
                var matchesBody = false;
                if (!matchesName)
                {
                    try
                    {
                        var text = File.ReadAllText(path, Encoding.UTF8);
                        matchesBody = text.Contains(query, StringComparison.OrdinalIgnoreCase);
                    }
                    catch { }
                }

                if (!matchesName && !matchesBody)
                {
                    continue;
                }
            }

            FilesList.Items.Add(new ListBoxItem { Tag = path, Content = name });
        }

        if (FilesList.Items.Count > 0)
        {
            FilesList.SelectedIndex = 0;
        }
        else
        {
            PreviewBox.Text = string.Empty;
        }
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    private void OnFileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (FilesList.SelectedItem is ListBoxItem item && item.Tag is string path && File.Exists(path))
        {
            try
            {
                PreviewBox.Text = File.ReadAllText(path, Encoding.UTF8);
            }
            catch
            {
                PreviewBox.Text = string.Empty;
            }
        }
    }

    private void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (FilesList.SelectedItem is ListBoxItem item && item.Tag is string path && File.Exists(path))
        {
            try { File.Delete(path); } catch { }
            LoadFiles();
        }
    }

    private void OnCopyClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(PreviewBox.Text))
        {
            System.Windows.Clipboard.SetText(PreviewBox.Text);
        }
    }
}
