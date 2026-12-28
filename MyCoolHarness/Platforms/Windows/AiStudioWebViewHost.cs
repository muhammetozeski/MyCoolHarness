#if WINDOWS
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.Web.WebView2.Core;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Infrastructure;
using MyCoolHarness.MainProject.Services.Platform;
using static MyCoolHarness.MainProject.zTests.Logger;

namespace MyCoolHarness.Platforms.Windows;

/// <summary>Manages lazy per-session stealth WebView2 windows backed by one shared <c>CoreWebView2Environment</c> on the persistent AI Studio profile.</summary>
public static class AiStudioWebViewHost
{
    const bool IsLogEnabled = true;
    const int VisibilityTimeoutSeconds = 5;
    const int CloseWindowTimeoutSeconds = 5;
    const int EnvironmentInitRetryCount = 2;
    const int EnvironmentInitAttemptTimeoutSeconds = 20;
    const int EnvironmentInitTotalTimeoutSeconds = 60;
    const int InitialAuthSettleTimeoutSeconds = 8;
    const int InitialAuthPollIntervalMs = 300;
    const string DefaultAiStudioUrl = "https://aistudio.google.com/prompts/new_chat";
    const string StealthBrowserArgs =
        "--disable-blink-features=AutomationControlled " +
        "--disable-background-timer-throttling " +
        "--disable-renderer-backgrounding " +
        "--disable-backgrounding-occluded-windows";

    const string DetectAuthJs = """
        (() => {
            if (location.hostname.includes('accounts.google')) return false;
            return location.hostname === 'aistudio.google.com' &&
                Boolean(document.querySelector('ms-prompt-box, ms-run-button, ms-autosize-textarea'));
        })()
        """;

    static readonly string[] WebViewEnvironmentVariables =
    [
        "WEBVIEW2_USER_DATA_FOLDER",
        "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS",
        "WEBVIEW2_DEFAULT_BACKGROUND_COLOR"
    ];

    static readonly SemaphoreSlim EnvironmentLock = new(1, 1);
    static readonly SemaphoreSlim SessionCreationLock = new(1, 1);
    static readonly ConcurrentDictionary<string, SessionWindowEntry> Sessions = new(StringComparer.Ordinal);
    static readonly ConcurrentDictionary<string, AiStudioBridgeStatus> LastStatuses = new(StringComparer.Ordinal);

    static CoreWebView2Environment? SharedEnvironment;
    static DispatcherQueue? MainUiDispatcherQueue;
    static bool HandlersRegistered;

    /// <summary>Stores the main WinUI 3 dispatcher queue used to construct the shared WebView2 environment and session windows.</summary>
    /// <param name="queue">Main window dispatcher queue.</param>
    public static void CaptureMainDispatcherQueue(DispatcherQueue queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        MainUiDispatcherQueue = queue;
    }

    /// <summary>Clears the three process-level WebView2 environment variables so the shared AI Studio environment avoids <c>0x8007139F</c>.</summary>
    public static void ClearWebView2ProcessEnvironmentVariables()
    {
        foreach (string name in WebViewEnvironmentVariables)
        {
            Environment.SetEnvironmentVariable(name, null, EnvironmentVariableTarget.Process);
        }
    }

    /// <summary>Connects all <see cref="AiStudioBrowserBridge"/> handlers to this host once per process.</summary>
    public static void RegisterBridgeHandlers()
    {
        if (HandlersRegistered)
        {
            return;
        }

        HandlersRegistered = true;
        AiStudioBrowserBridge.EnsureSessionWindowHandler = EnsureSessionWindowAsync;
        AiStudioBrowserBridge.SetWindowVisibilityHandler = SetWindowVisibilityAsync;
        AiStudioBrowserBridge.EvaluateScriptHandler = EvaluateScriptAsync;
        AiStudioBrowserBridge.UploadDiskFilesHandler = UploadDiskFilesAsync;
        AiStudioBrowserBridge.GetStatusHandler = GetStatusAsync;
        AiStudioBrowserBridge.CloseSessionWindowHandler = CloseSessionWindowAsync;
        AiStudioBrowserBridge.CloseAllWindowsHandler = CloseAllWindowsAsync;
    }

    /// <summary>Returns the existing session window or lazily creates one on the shared environment without spawning windows at startup.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="initialUrl">Optional AI Studio prompt URL.</param>
    /// <param name="inPrivate">Whether to isolate cookies and storage in InPrivate mode.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Current bridge status for the session.</returns>
    public static async Task<AiStudioBridgeStatus> EnsureSessionWindowAsync(
        string sessionId,
        string? initialUrl,
        bool inPrivate,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return CreateIdleStatus("Session ID is required.");
        }

        if (Sessions.TryGetValue(sessionId, out SessionWindowEntry? existing) && existing.HasCoreWebView && !existing.IsClosed)
        {
            return await EnsureExistingSessionUrlAndStatusAsync(existing, sessionId, initialUrl, ct).WaitAsync(ct);
        }

        await SessionCreationLock.WaitAsync(ct).WaitAsync(ct);
        try
        {
            if (Sessions.TryGetValue(sessionId, out existing) && existing.HasCoreWebView && !existing.IsClosed)
            {
                return await EnsureExistingSessionUrlAndStatusAsync(existing, sessionId, initialUrl, ct).WaitAsync(ct);
            }

            DispatcherQueue queue = MainUiDispatcherQueue
                ?? FramelessWindowHost.MainDispatcherQueue
                ?? throw new InvalidOperationException("Main WinUI dispatcher queue is not ready.");
            CoreWebView2Environment environment = await EnsureSharedEnvironmentAsync(queue, ct).WaitAsync(ct);
            SessionWindowEntry created = await AiStudioSessionWindow.CreateAndInitializeAsync(
                sessionId,
                initialUrl ?? DefaultAiStudioUrl,
                inPrivate,
                environment,
                queue,
                static closedEntry =>
                {
                    Sessions.TryRemove(closedEntry.SessionId, out _);
                    LastStatuses.TryRemove(closedEntry.SessionId, out _);
                },
                ct).WaitAsync(ct);

            Sessions[sessionId] = created;
            return await WaitForInitialAuthSettleAsync(sessionId, ct).WaitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Log($"[AiStudioWebViewHost] EnsureSessionWindowAsync failed for '{sessionId}': {ex.Message}", LogLevel.Error, isRun: IsLogEnabled);
            return CreateIdleStatus($"Failed to open AI Studio window: {ex.Message}");
        }
        finally
        {
            SessionCreationLock.Release();
        }
    }

    /// <summary>Toggles an open session window between stealth off-screen mode and interactive on-screen mode.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="visible">True to display the window on-screen; false to keep it stealth-hidden.</param>
    /// <returns>Task completing once visibility changes.</returns>
    public static async Task SetWindowVisibilityAsync(string sessionId, bool visible)
    {
        if (!Sessions.TryGetValue(sessionId, out SessionWindowEntry? entry) ||
            entry.IsClosed ||
            entry.HostDispatcherQueue is null)
        {
            return;
        }

        using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(VisibilityTimeoutSeconds));
        bool applied = await AiStudioSessionWindow.RunOnDispatcherAsync(
            entry.HostDispatcherQueue,
            () => Task.FromResult(visible ? AiStudioSessionWindow.ApplyVisible(entry) : AiStudioSessionWindow.ApplyStealthHidden(entry)),
            timeoutCts.Token,
            entry.InPrivate).WaitAsync(timeoutCts.Token);

        if (!applied)
        {
            using IDisposable? scope = entry.InPrivate ? BeginEphemeralScope() : null;
            Log($"[AiStudioWebViewHost] Window visibility change (visible={visible}) did not complete cleanly for '{sessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
        }

        _ = await GetStatusAsync(sessionId, timeoutCts.Token).WaitAsync(timeoutCts.Token);
    }

    /// <summary>Evaluates JavaScript in the session window via CDP <c>Runtime.evaluate</c> with promise awaiting.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="jsExpression">JavaScript code to run.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Result string or JSON text, or null when the session window is absent or JS evaluates to null/undefined.</returns>
    public static async Task<string?> EvaluateScriptAsync(string sessionId, string jsExpression, CancellationToken ct = default)
    {
        if (!Sessions.TryGetValue(sessionId, out SessionWindowEntry? entry) ||
            !entry.HasCoreWebView ||
            entry.IsClosed)
        {
            return null;
        }

        try
        {
            using IDisposable? scope = entry.InPrivate ? BeginEphemeralScope() : null;
            return await AiStudioSessionWindow.EvaluateCdpRuntimeAsync(entry, jsExpression, true, ct).WaitAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            using IDisposable? scope = entry.InPrivate ? BeginEphemeralScope() : null;
            Log($"[AiStudioWebViewHost] EvaluateScriptAsync failed for '{sessionId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            throw;
        }
    }

    /// <summary>Uploads local disk files into the session's AI Studio prompt via CDP <c>DOM.setFileInputFiles</c>.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="filePaths">Fully qualified local file paths to attach.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Verified upload outcome.</returns>
    public static Task<AiStudioFileUploadResult> UploadDiskFilesAsync(string sessionId, string[] filePaths, CancellationToken ct = default)
    {
        if (!Sessions.TryGetValue(sessionId, out SessionWindowEntry? entry) ||
            !entry.HasCoreWebView ||
            entry.IsClosed)
        {
            return Task.FromResult(new AiStudioFileUploadResult(false, 0, "AI Studio session window is not open."));
        }

        return AiStudioCdpUploader.UploadDiskFilesAsync(entry, filePaths, ct).WaitAsync(ct);
    }

    /// <summary>Queries readiness, authentication state, URL, and visibility for a session window.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Current <see cref="AiStudioBridgeStatus"/> snapshot.</returns>
    public static async Task<AiStudioBridgeStatus> GetStatusAsync(string sessionId, CancellationToken ct = default)
    {
        if (!Sessions.TryGetValue(sessionId, out SessionWindowEntry? entry) ||
            !entry.HasCoreWebView ||
            entry.IsClosed)
        {
            return CreateIdleStatus("AI Studio session window is not opened yet.");
        }

        bool isAuthenticated;
        try
        {
            string? authResult = await AiStudioSessionWindow.EvaluateCdpRuntimeAsync(entry, DetectAuthJs, false, ct).WaitAsync(ct);
            isAuthenticated = string.Equals(authResult, "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            using IDisposable? scope = entry.InPrivate ? BeginEphemeralScope() : null;
            Log($"[AiStudioWebViewHost] Auth check failed on '{sessionId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            bool preservedAuth = LastStatuses.TryGetValue(sessionId, out AiStudioBridgeStatus? known) && known.IsAuthenticated;
            return new AiStudioBridgeStatus(
                true,
                preservedAuth,
                entry.CurrentUrl,
                entry.IsVisible,
                entry.BrowserIdentityId,
                $"AI Studio status check failed: {ex.Message}");
        }

        string detail = isAuthenticated
            ? "AI Studio ready and signed in."
            : "Open the AI Studio window to complete Google sign-in.";
        AiStudioBridgeStatus status = new(true, isAuthenticated, entry.CurrentUrl, entry.IsVisible, entry.BrowserIdentityId, detail);

        if (!LastStatuses.TryGetValue(sessionId, out AiStudioBridgeStatus? previous) || previous != status)
        {
            LastStatuses[sessionId] = status;
            AiStudioBrowserBridge.RaiseStatusChanged(status);
        }

        return status;
    }

    static async Task<AiStudioBridgeStatus> WaitForInitialAuthSettleAsync(string sessionId, CancellationToken ct)
    {
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(InitialAuthSettleTimeoutSeconds);
        AiStudioBridgeStatus status = await GetStatusAsync(sessionId, ct).WaitAsync(ct);
        while (!status.IsAuthenticated &&
               status.IsInitialized &&
               !(status.CurrentUrl?.Contains("accounts.google", StringComparison.OrdinalIgnoreCase) ?? false) &&
               DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(InitialAuthPollIntervalMs, ct).WaitAsync(ct);
            status = await GetStatusAsync(sessionId, ct).WaitAsync(ct);
        }

        return status;
    }

    /// <summary>Closes the browser window bound to <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <returns>Task completing once the window close call finishes.</returns>
    public static async Task CloseSessionWindowAsync(string sessionId)
    {
        LastStatuses.TryRemove(sessionId, out _);
        if (Sessions.TryRemove(sessionId, out SessionWindowEntry? entry))
        {
            await AiStudioSessionWindow.CloseEntryAsync(entry).WaitAsync(TimeSpan.FromSeconds(CloseWindowTimeoutSeconds));
        }
    }

    /// <summary>Closes every open AI Studio session window asynchronously.</summary>
    /// <returns>Task completing once all windows have been closed.</returns>
    public static async Task CloseAllWindowsAsync()
    {
        SessionWindowEntry[] entries = [.. Sessions.Values];
        Sessions.Clear();
        LastStatuses.Clear();
        foreach (SessionWindowEntry entry in entries)
        {
            await AiStudioSessionWindow.CloseEntryAsync(entry).WaitAsync(TimeSpan.FromSeconds(CloseWindowTimeoutSeconds));
        }
    }

    /// <summary>Synchronously closes every open AI Studio session window during main window teardown on the UI thread.</summary>
    public static void CloseAllWindowsSynchronously()
    {
        SessionWindowEntry[] entries = [.. Sessions.Values];
        Sessions.Clear();
        LastStatuses.Clear();
        foreach (SessionWindowEntry entry in entries)
        {
            entry.IsClosed = true;
            entry.HasCoreWebView = false;
            try
            {
                entry.Window?.Close();
            }
            catch (Exception ex)
            {
                using IDisposable? scope = entry.InPrivate ? BeginEphemeralScope() : null;
                Log($"[AiStudioWebViewHost] Failed closing session window '{entry.SessionId}' during teardown: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }
    }

    static async Task<AiStudioBridgeStatus> EnsureExistingSessionUrlAndStatusAsync(
        SessionWindowEntry existing,
        string sessionId,
        string? initialUrl,
        CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(initialUrl))
        {
            string resolvedTarget = AiStudioSessionWindow.ResolveTargetUrl(initialUrl);
            bool targetIsNewChat = resolvedTarget.EndsWith("/prompts/new_chat", StringComparison.OrdinalIgnoreCase);
            bool alreadyInSavedPrompt = !string.IsNullOrWhiteSpace(existing.CurrentUrl) &&
                existing.CurrentUrl.Contains("aistudio.google.com/prompts/", StringComparison.OrdinalIgnoreCase) &&
                !existing.CurrentUrl.EndsWith("/prompts/new_chat", StringComparison.OrdinalIgnoreCase);
            if (!(targetIsNewChat && alreadyInSavedPrompt) &&
                !string.Equals(existing.CurrentUrl, resolvedTarget, StringComparison.Ordinal))
            {
                await AiStudioSessionWindow.NavigateAsync(existing, resolvedTarget, ct).WaitAsync(ct);
                return await WaitForInitialAuthSettleAsync(sessionId, ct).WaitAsync(ct);
            }
        }

        return await WaitForInitialAuthSettleAsync(sessionId, ct).WaitAsync(ct);
    }

    static async Task<CoreWebView2Environment> EnsureSharedEnvironmentAsync(DispatcherQueue queue, CancellationToken ct)
    {
        if (SharedEnvironment is not null)
        {
            return SharedEnvironment;
        }

        await EnvironmentLock.WaitAsync(ct).WaitAsync(ct);
        try
        {
            if (SharedEnvironment is not null)
            {
                return SharedEnvironment;
            }

            ClearWebView2ProcessEnvironmentVariables();
            Directory.CreateDirectory(AppPaths.AiStudioBrowserProfileDirectory);
            CoreWebView2Environment created = await Resilience.ExecuteResilientlyAsync(
                token => AiStudioSessionWindow.RunOnDispatcherAsync(queue, async () =>
                {
                    CoreWebView2EnvironmentOptions options = new()
                    {
                        AdditionalBrowserArguments = StealthBrowserArgs,
                        AreBrowserExtensionsEnabled = false,
                        EnableTrackingPrevention = false,
                        ExclusiveUserDataFolderAccess = false
                    };
                    return await CoreWebView2Environment.CreateWithOptionsAsync(
                        null,
                        AppPaths.AiStudioBrowserProfileDirectory,
                        options).AsTask().WaitAsync(token);
                }, token).WaitAsync(token),
                IsTransientEnvironmentError,
                cancellationToken: ct,
                retryCount: EnvironmentInitRetryCount,
                attemptTimeout: TimeSpan.FromSeconds(EnvironmentInitAttemptTimeoutSeconds),
                totalTimeout: TimeSpan.FromSeconds(EnvironmentInitTotalTimeoutSeconds)).WaitAsync(ct);

            SharedEnvironment = created;
            Log($"[AiStudioWebViewHost] Created shared CoreWebView2Environment at '{AppPaths.AiStudioBrowserProfileDirectory}'.", isRun: IsLogEnabled);
            return created;
        }
        finally
        {
            EnvironmentLock.Release();
        }
    }

    static bool IsTransientEnvironmentError(Exception ex) =>
        ex is IOException or TimeoutException or COMException;

    static AiStudioBridgeStatus CreateIdleStatus(string message) =>
        new(false, false, string.Empty, false, BrowserIdentityCatalog.GetById(Settings.AiStudioBrowserIdentity.Value).Id, message);
}
#endif
