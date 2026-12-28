namespace MyCoolHarness.MainProject.Infrastructure;

/// <summary>Identifies severity levels for configuration notifications forwarded to the host interface.</summary>
public enum NotificationType
{
    /// <summary>Informational notification.</summary>
    Info,

    /// <summary>Recoverable warning notification.</summary>
    Warning
}

/// <summary>Routes configuration diagnostics to the application logger and subscribed UI listeners.</summary>
public static class NotificationService
{
    internal const bool IsLogEnabled = true;

    /// <summary>Raised whenever a notification is added.</summary>
    public static event Action<string, NotificationType>? Received;

    /// <summary>Records a configuration diagnostic and forwards it to subscribed host interfaces.</summary>
    /// <param name="message">The diagnostic message text.</param>
    /// <param name="type">Severity level presented by the host.</param>
    public static void Add(string message, NotificationType type = NotificationType.Info)
    {
        Log($"[Settings] [{type}] {message}", isRun: IsLogEnabled);
        Received?.Invoke(message, type);
    }
}
