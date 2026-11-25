namespace GeminiLiveWidget.Models;

/// <summary>
/// Represents the operational state of the Floating Live Widget.
/// </summary>
public enum WidgetState
{
    Hidden,
    Idle,
    Connecting,
    Listening,
    Speaking,
    Error
}
