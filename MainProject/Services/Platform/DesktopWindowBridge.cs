using System.Net;
using System.Net.Sockets;

namespace MyCoolHarness.MainProject.Services.Platform;

/// <summary>Routes desktop window, clipboard, picker, screenshot, process-job, and external URL calls to the Windows host.</summary>
public static class DesktopWindowBridge
{
    const bool IsLogEnabled = true;

    /// <summary>Gets or sets the host callback that attaches a child process ID to the job tracker.</summary>
    public static Action<int>? RegisterChildProcessHandler { get; set; }

    /// <summary>Gets or sets the host callback that shows a native open-file dialog.</summary>
    public static Func<string, bool, string[], Task<IReadOnlyList<string>>>? PickFilesHandler { get; set; }

    /// <summary>Gets or sets the host callback that shows a native folder picker dialog.</summary>
    public static Func<string, string?, Task<string?>>? PickFolderHandler { get; set; }

    /// <summary>Gets or sets the host callback that reads plain text from the clipboard.</summary>
    public static Func<Task<string?>>? ReadClipboardTextHandler { get; set; }

    /// <summary>Gets or sets the host callback that writes plain text to the clipboard.</summary>
    public static Func<string, Task>? WriteClipboardTextHandler { get; set; }

    /// <summary>Gets or sets the host callback that reads image bytes from the clipboard.</summary>
    public static Func<Task<(byte[] Bytes, string MimeType, string SuggestedFileName)?>>? ReadClipboardImageHandler { get; set; }

    /// <summary>Gets or sets the host callback that captures the primary screen as PNG bytes.</summary>
    public static Func<Task<(byte[] PngBytes, int Width, int Height)?>>? CaptureScreenHandler { get; set; }

    /// <summary>Gets or sets the host callback that launches a validated external HTTP or HTTPS URL.</summary>
    public static Action<string>? OpenExternalUrlHandler { get; set; }

    /// <summary>Gets or sets the host callback that restores and focuses the main window.</summary>
    public static Action? RestoreMainWindowFocusHandler { get; set; }

    /// <summary>Gets or sets the host callback that minimizes the main window.</summary>
    public static Action? MinimizeMainWindowHandler { get; set; }

    /// <summary>Gets or sets the host callback that closes the main window.</summary>
    public static Action? CloseMainWindowHandler { get; set; }

    /// <summary>Gets or sets the host callback that updates the transparent hit-test alpha threshold.</summary>
    public static Action<byte>? SetMinimumClickableAlphaHandler { get; set; }

    /// <summary>Gets or sets the host callback that saves a screenshot of the main window to a PNG path.</summary>
    public static Func<string, Task<bool>>? CaptureMainWindowScreenshotHandler { get; set; }

    /// <summary>Registers a child process ID with the host job object so it terminates with the application.</summary>
    /// <param name="pid">Operating system process identifier.</param>
    public static void RegisterChildProcess(int pid)
    {
        if (pid <= 0)
        {
            Log($"[DesktopWindowBridge] Ignored invalid child process ID {pid}.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        if (RegisterChildProcessHandler is not { } handler)
        {
            Log($"[DesktopWindowBridge] RegisterChildProcessHandler not registered for PID {pid}.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        handler(pid);
    }

    /// <summary>Opens the host file picker dialog and returns selected absolute paths.</summary>
    /// <param name="title">Dialog window title.</param>
    /// <param name="allowMultiple">Whether multi-selection is enabled.</param>
    /// <param name="extensions">Optional allowed file extensions.</param>
    /// <returns>Selected file paths, or an empty list when canceled or unavailable.</returns>
    public static Task<IReadOnlyList<string>> PickFilesAsync(string title, bool allowMultiple, params string[] extensions)
    {
        if (PickFilesHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] PickFilesHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        return handler(title, allowMultiple, extensions ?? []);
    }

    /// <summary>Opens the host folder picker dialog and returns the selected directory path.</summary>
    /// <param name="title">Dialog window title.</param>
    /// <param name="initialDirectory">Optional starting folder path.</param>
    /// <returns>Selected folder path, or null when canceled or unavailable.</returns>
    public static Task<string?> PickFolderAsync(string title, string? initialDirectory = null)
    {
        if (PickFolderHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] PickFolderHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult<string?>(null);
        }

        return handler(title, initialDirectory);
    }

    /// <summary>Reads plain text from the system clipboard via the host handler.</summary>
    /// <returns>Clipboard text, or null when empty or unavailable.</returns>
    public static Task<string?> ReadClipboardTextAsync()
    {
        if (ReadClipboardTextHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] ReadClipboardTextHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult<string?>(null);
        }

        return handler();
    }

    /// <summary>Writes plain text to the system clipboard via the host handler.</summary>
    /// <param name="text">Text to place on the clipboard.</param>
    /// <returns>A task that completes when the host finishes writing.</returns>
    public static Task WriteClipboardTextAsync(string text)
    {
        if (WriteClipboardTextHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] WriteClipboardTextHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.CompletedTask;
        }

        return handler(text ?? string.Empty);
    }

    /// <summary>Reads image bytes from the system clipboard via the host handler.</summary>
    /// <returns>Image payload tuple, or null when the clipboard has no image or no handler is registered.</returns>
    public static Task<(byte[] Bytes, string MimeType, string SuggestedFileName)?> ReadClipboardImageAsync()
    {
        if (ReadClipboardImageHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] ReadClipboardImageHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult<(byte[] Bytes, string MimeType, string SuggestedFileName)?>(null);
        }

        return handler();
    }

    /// <summary>Captures a PNG screenshot of the desktop screen via the host handler.</summary>
    /// <returns>PNG bytes and dimensions, or null when capture fails or no handler is registered.</returns>
    public static Task<(byte[] PngBytes, int Width, int Height)?> CaptureScreenAsync()
    {
        if (CaptureScreenHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] CaptureScreenHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult<(byte[] PngBytes, int Width, int Height)?>(null);
        }

        return handler();
    }

    /// <summary>Validates that <paramref name="url"/> is an external HTTP or HTTPS address before forwarding it to the host handler.</summary>
    /// <param name="url">Candidate URL string.</param>
    /// <returns>True when the URL passed validation and was passed to <see cref="OpenExternalUrlHandler"/>; otherwise false.</returns>
    public static bool OpenExternalUrl(string url)
    {
        if (!TryValidateExternalUrl(url, out Uri? validatedUri) || validatedUri is null)
        {
            Log($"[DesktopWindowBridge] Rejected disallowed external URL: '{url}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }

        if (OpenExternalUrlHandler is not { } handler)
        {
            Log($"[DesktopWindowBridge] OpenExternalUrlHandler is not registered for '{validatedUri.AbsoluteUri}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }

        handler(validatedUri.AbsoluteUri);
        return true;
    }

    /// <summary>Restores and focuses the main application window via the host handler.</summary>
    public static void RestoreMainWindowFocus()
    {
        if (RestoreMainWindowFocusHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] RestoreMainWindowFocusHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        handler();
    }

    /// <summary>Minimizes the main application window via the host handler.</summary>
    public static void MinimizeMainWindow()
    {
        if (MinimizeMainWindowHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] MinimizeMainWindowHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        handler();
    }

    /// <summary>Closes the main application window via the host handler.</summary>
    public static void CloseMainWindow()
    {
        if (CloseMainWindowHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] CloseMainWindowHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        handler();
    }

    /// <summary>Updates the minimum alpha value considered clickable on the frameless window surface.</summary>
    /// <param name="alpha">Alpha threshold between 0 and 255.</param>
    public static void SetMinimumClickableAlpha(byte alpha)
    {
        if (SetMinimumClickableAlphaHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] SetMinimumClickableAlphaHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        handler(alpha);
    }

    /// <summary>Captures a PNG screenshot of the main application window to <paramref name="outputPngPath"/>.</summary>
    /// <param name="outputPngPath">Destination PNG file path.</param>
    /// <returns>True when the host saved the screenshot; otherwise false.</returns>
    public static Task<bool> CaptureMainWindowScreenshotAsync(string outputPngPath)
    {
        if (string.IsNullOrWhiteSpace(outputPngPath))
        {
            Log("[DesktopWindowBridge] Rejected empty screenshot output path.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult(false);
        }

        if (CaptureMainWindowScreenshotHandler is not { } handler)
        {
            Log("[DesktopWindowBridge] CaptureMainWindowScreenshotHandler is not registered.", LogLevel.Warning, isRun: IsLogEnabled);
            return Task.FromResult(false);
        }

        return handler(outputPngPath);
    }

    static bool TryValidateExternalUrl(string? url, out Uri? validatedUri)
    {
        validatedUri = null;
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string host = uri.DnsSafeHost.Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(host))
        {
            return false;
        }

        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IPAddress.TryParse(host, out IPAddress? ipAddress))
        {
            if (ipAddress.IsIPv4MappedToIPv6)
            {
                ipAddress = ipAddress.MapToIPv4();
            }

            if (IPAddress.IsLoopback(ipAddress) ||
                ipAddress.Equals(IPAddress.Any) ||
                ipAddress.Equals(IPAddress.IPv6Any))
            {
                return false;
            }

            if (ipAddress.AddressFamily == AddressFamily.InterNetwork && ipAddress.GetAddressBytes()[0] == 0)
            {
                return false;
            }
        }

        validatedUri = uri;
        return true;
    }
}
