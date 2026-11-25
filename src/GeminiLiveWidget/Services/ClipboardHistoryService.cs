namespace GeminiLiveWidget.Services;

/// <summary>
/// Thread-safe, most-recent-first history of up to <see cref="MaxItems"/> unique non-empty clipboard strings.
/// Re-adding an existing item moves it to the front.
/// </summary>
public sealed class ClipboardHistoryService
{
    public const int MaxItems = 5;

    private readonly object _gate = new();
    private readonly List<string> _items = new(MaxItems);

    public void Add(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        lock (_gate)
        {
            _items.Remove(text);
            _items.Insert(0, text);
            if (_items.Count > MaxItems)
            {
                _items.RemoveRange(MaxItems, _items.Count - MaxItems);
            }
        }
    }

    public IReadOnlyList<string> GetItems()
    {
        lock (_gate)
        {
            return _items.ToArray();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _items.Clear();
        }
    }
}
