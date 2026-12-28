namespace MyCoolHarness.MainProject.Events;

/// <summary>
/// Application-wide lightweight event bus for cross-component notifications such as theme changes.
/// </summary>
public static class MainEvents
{
    /// <summary>Raised when a global state event is published.</summary>
    public static event Action<string, object?>? OnDataChanged;

    /// <summary>Publishes a named application event with an optional payload.</summary>
    /// <param name="eventName">Event identifier subscribed to by listeners.</param>
    /// <param name="data">Optional event payload.</param>
    public static void Trigger(string eventName, object? data = null)
    {
        OnDataChanged?.Invoke(eventName, data);
    }
}
