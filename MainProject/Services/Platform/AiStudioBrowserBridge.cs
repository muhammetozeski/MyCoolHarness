using System.Threading;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Platform;

/// <summary>Routes AI Studio browser automation calls and lifecycle events between platform hosts and provider code.</summary>
public static class AiStudioBrowserBridge
{
    const bool IsLogEnabled = true;

    /// <summary>Raised when an AI Studio session browser window reports updated readiness or sign-in status.</summary>
    public static event Action<AiStudioBridgeStatus>? StatusChanged;

    /// <summary>Raised when an AI Studio session navigates to a new conversation URL.</summary>
    public static event Action<string, string>? SessionPromptUrlChanged;

    /// <summary>Gets or sets the host callback that creates or reuses a browser window for a session.</summary>
    public static Func<string, string?, bool, CancellationToken, Task<AiStudioBridgeStatus>>? EnsureSessionWindowHandler { get; set; }

    /// <summary>Gets or sets the host callback that toggles visibility for a session browser window.</summary>
    public static Func<string, bool, Task>? SetWindowVisibilityHandler { get; set; }

    /// <summary>Gets or sets the host callback that evaluates a JavaScript expression inside a session window.</summary>
    public static Func<string, string, CancellationToken, Task<string?>>? EvaluateScriptHandler { get; set; }

    /// <summary>Gets or sets the host callback that attaches disk files to the active AI Studio prompt input.</summary>
    public static Func<string, string[], CancellationToken, Task<AiStudioFileUploadResult>>? UploadDiskFilesHandler { get; set; }

    /// <summary>Gets or sets the host callback that queries live status for a session browser window.</summary>
    public static Func<string, CancellationToken, Task<AiStudioBridgeStatus>>? GetStatusHandler { get; set; }

    /// <summary>Gets or sets the host callback that closes a single session browser window.</summary>
    public static Func<string, Task>? CloseSessionWindowHandler { get; set; }

    /// <summary>Gets or sets the host callback that closes every open session browser window.</summary>
    public static Func<Task>? CloseAllWindowsHandler { get; set; }

    /// <summary>Publishes a status update to all <see cref="StatusChanged"/> subscribers.</summary>
    /// <param name="status">Latest browser bridge status snapshot.</param>
    public static void RaiseStatusChanged(AiStudioBridgeStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        StatusChanged?.Invoke(status);
    }

    /// <summary>Publishes a conversation URL update to all <see cref="SessionPromptUrlChanged"/> subscribers.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="url">New AI Studio conversation URL.</param>
    public static void RaiseSessionPromptUrlChanged(string sessionId, string url)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        SessionPromptUrlChanged?.Invoke(sessionId, url);
    }

    /// <summary>Ensures a browser window exists for <paramref name="sessionId"/> and navigates it when requested.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="initialUrl">Optional AI Studio prompt URL to open.</param>
    /// <param name="inPrivate">Whether to isolate storage for an ephemeral session.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Current browser status for the session window.</returns>
    public static Task<AiStudioBridgeStatus> EnsureSessionWindowAsync(
        string sessionId,
        string? initialUrl,
        bool inPrivate,
        CancellationToken ct = default)
    {
        if (EnsureSessionWindowHandler is not { } handler)
        {
            Log($"[AiStudioBrowserBridge] EnsureSessionWindowHandler is not registered for session '{sessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult(CreateUnregisteredStatus("Browser host handler is not registered."));
        }

        return handler(sessionId, initialUrl, inPrivate, ct);
    }

    /// <summary>Shows or stealth-hides the browser window belonging to <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="visible">True to display the window interactively; false to keep it hidden off-screen.</param>
    /// <returns>A task that completes when visibility updates.</returns>
    public static Task SetWindowVisibilityAsync(string sessionId, bool visible)
    {
        if (SetWindowVisibilityHandler is not { } handler)
        {
            Log($"[AiStudioBrowserBridge] SetWindowVisibilityHandler is not registered for session '{sessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.CompletedTask;
        }

        return handler(sessionId, visible);
    }

    /// <summary>Evaluates a JavaScript expression inside the target session browser window.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="jsExpression">JavaScript code to execute.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Serialized result string, or null when no value or handler exists.</returns>
    public static Task<string?> EvaluateScriptAsync(string sessionId, string jsExpression, CancellationToken ct = default)
    {
        if (EvaluateScriptHandler is not { } handler)
        {
            Log($"[AiStudioBrowserBridge] EvaluateScriptHandler is not registered for session '{sessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult<string?>(null);
        }

        return handler(sessionId, jsExpression, ct);
    }

    /// <summary>Uploads one or more disk files into the AI Studio prompt box for <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="filePaths">Absolute paths of files to attach.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Upload outcome metadata.</returns>
    public static Task<AiStudioFileUploadResult> UploadDiskFilesAsync(string sessionId, string[] filePaths, CancellationToken ct = default)
    {
        if (UploadDiskFilesHandler is not { } handler)
        {
            Log($"[AiStudioBrowserBridge] UploadDiskFilesHandler is not registered for session '{sessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult(new AiStudioFileUploadResult(false, 0, "Browser host upload handler is not registered."));
        }

        return handler(sessionId, filePaths ?? [], ct);
    }

    /// <summary>Queries the current readiness and authentication status for <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Current browser status snapshot.</returns>
    public static Task<AiStudioBridgeStatus> GetStatusAsync(string sessionId, CancellationToken ct = default)
    {
        if (GetStatusHandler is not { } handler)
        {
            Log($"[AiStudioBrowserBridge] GetStatusHandler is not registered for session '{sessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult(CreateUnregisteredStatus("Browser host status handler is not registered."));
        }

        return handler(sessionId, ct);
    }

    /// <summary>Closes the browser window bound to <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <returns>A task that completes when the window closes.</returns>
    public static Task CloseSessionWindowAsync(string sessionId)
    {
        if (CloseSessionWindowHandler is not { } handler)
        {
            Log($"[AiStudioBrowserBridge] CloseSessionWindowHandler is not registered for session '{sessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.CompletedTask;
        }

        return handler(sessionId);
    }

    /// <summary>Closes every open AI Studio browser window managed by the host.</summary>
    /// <returns>A task that completes when all windows close.</returns>
    public static Task CloseAllWindowsAsync()
    {
        if (CloseAllWindowsHandler is not { } handler)
        {
            Log("[AiStudioBrowserBridge] CloseAllWindowsHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.CompletedTask;
        }

        return handler();
    }

    static AiStudioBridgeStatus CreateUnregisteredStatus(string message) =>
        new(false, false, string.Empty, false, BrowserIdentityCatalog.ChromeWin11.Id, message);
}
