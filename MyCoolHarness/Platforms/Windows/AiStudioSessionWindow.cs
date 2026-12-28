#if WINDOWS
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;
using MyCoolHarness.MainProject.Constants;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Infrastructure;
using MyCoolHarness.MainProject.Services.Platform;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using WinRT.Interop;
using static MyCoolHarness.MainProject.zTests.Logger;

namespace MyCoolHarness.Platforms.Windows;

/// <summary>Tracks per-session AI Studio WinUI 3 window state with plain CLR thread-safe readiness and dispatcher fields.</summary>
internal sealed class SessionWindowEntry
{
    /// <summary>Harness session identifier bound to this window.</summary>
    public required string SessionId { get; init; }

    /// <summary>Indicates whether the session uses InPrivate storage inside the shared browser environment.</summary>
    public required bool InPrivate { get; init; }

    /// <summary>Plain CLR flag indicating whether <c>CoreWebView2</c> is initialized; safe to inspect off the UI thread.</summary>
    public volatile bool HasCoreWebView;

    /// <summary>WinUI dispatcher queue owning <see cref="Window"/> and <see cref="WebView"/>; safe to read off the UI thread.</summary>
    public DispatcherQueue? HostDispatcherQueue;

    /// <summary>Native WinUI 3 window hosting the AI Studio WebView2 control.</summary>
    public Microsoft.UI.Xaml.Window? Window;

    /// <summary>Embedded WinUI 3 WebView2 control displaying Google AI Studio.</summary>
    public WebView2? WebView;

    /// <summary>Top-level Win32 handle of <see cref="Window"/>.</summary>
    public HWND WindowHandle;

    /// <summary>Whether the window is currently positioned on-screen and opaque.</summary>
    public volatile bool IsVisible;

    /// <summary>Whether the window has been closed or is shutting down.</summary>
    public volatile bool IsClosed;

    /// <summary>Last observed page URL string.</summary>
    public string CurrentUrl = string.Empty;

    /// <summary>Last AI Studio prompt URL broadcast through <see cref="AiStudioBrowserBridge"/>.</summary>
    public string LastBroadcastPromptUrl = string.Empty;

    /// <summary>Identifier of the applied <see cref="BrowserIdentityProfile"/>.</summary>
    public string BrowserIdentityId = BrowserIdentityCatalog.ChromeWin11.Id;
}

/// <summary>Creates, stealth-hides, shows, navigates, and executes CDP calls inside per-session AI Studio WebView2 windows.</summary>
internal static class AiStudioSessionWindow
{
    const bool IsLogEnabled = true;
    const int StealthWidth = 1440;
    const int StealthHeight = 960;
    const int StealthX = -32000;
    const int StealthY = -32000;
    const int VisibleWidth = 1280;
    const int VisibleHeight = 860;
    const int VisibleX = 120;
    const int VisibleY = 80;
    const int CoreInitRetryCount = 1;
    const int CoreInitAttemptTimeoutSeconds = 20;
    const int CoreInitTotalTimeoutSeconds = 45;
    const int CloseTimeoutSeconds = 5;
    const int NavigationAuthCheckTimeoutSeconds = 10;
    const string DefaultAiStudioUrl = "https://aistudio.google.com/prompts/new_chat";

    const WINDOW_EX_STYLE StealthExStyleFlags =
        WINDOW_EX_STYLE.WS_EX_TOOLWINDOW |
        WINDOW_EX_STYLE.WS_EX_NOACTIVATE |
        WINDOW_EX_STYLE.WS_EX_TRANSPARENT |
        WINDOW_EX_STYLE.WS_EX_LAYERED;

    /// <summary>Creates a lazy WinUI 3 window and initializes its WebView2 against the shared environment.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="initialUrl">Optional AI Studio prompt URL to open.</param>
    /// <param name="inPrivate">Whether to isolate cookies and storage in InPrivate mode.</param>
    /// <param name="sharedEnvironment">Shared <c>CoreWebView2Environment</c> bound to the persistent AI Studio profile directory.</param>
    /// <param name="uiQueue">Main WinUI 3 dispatcher queue.</param>
    /// <param name="onClosed">Callback invoked when the window closes.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The initialized <see cref="SessionWindowEntry"/>.</returns>
    public static async Task<SessionWindowEntry> CreateAndInitializeAsync(
        string sessionId,
        string? initialUrl,
        bool inPrivate,
        CoreWebView2Environment sharedEnvironment,
        DispatcherQueue uiQueue,
        Action<SessionWindowEntry> onClosed,
        CancellationToken ct)
    {
        BrowserIdentityProfile profile = BrowserIdentityCatalog.GetById(Settings.AiStudioBrowserIdentity.Value);
        string targetUrl = ResolveTargetUrl(initialUrl);
        using IDisposable? ephemeralScope = inPrivate ? BeginEphemeralScope() : null;
        SessionWindowEntry entry = await RunOnDispatcherAsync(uiQueue, () =>
            Task.FromResult(CreateWindowEntryOnUiThread(sessionId, inPrivate, profile, targetUrl, uiQueue, onClosed)), ct, inPrivate).WaitAsync(ct);

        try
        {
            await Resilience.ExecuteResilientlyAsync(
                token => RunOnDispatcherAsync(uiQueue, async () =>
                {
                    WebView2 webView = entry.WebView ?? throw new InvalidOperationException("AI Studio WebView2 control is unavailable.");
                    CoreWebView2ControllerOptions controllerOptions = sharedEnvironment.CreateCoreWebView2ControllerOptions();
                    if (inPrivate) controllerOptions.IsInPrivateModeEnabled = true;
                    await webView.EnsureCoreWebView2Async(sharedEnvironment, controllerOptions).AsTask().WaitAsync(token);
                    return true;
                }, token, inPrivate).WaitAsync(token),
                static ex => ex is COMException or TimeoutException,
                cancellationToken: ct,
                retryCount: CoreInitRetryCount,
                attemptTimeout: TimeSpan.FromSeconds(CoreInitAttemptTimeoutSeconds),
                totalTimeout: TimeSpan.FromSeconds(CoreInitTotalTimeoutSeconds)).WaitAsync(ct);

            await RunOnDispatcherAsync(uiQueue, () => ConfigureInitializedCoreAsync(entry, profile, targetUrl, ct), ct, inPrivate).WaitAsync(ct);
            LogForSession(inPrivate, $"[AiStudioSessionWindow] Created session '{sessionId}' (inPrivate={inPrivate}, identity={profile.Id}, url='{targetUrl}').");
            return entry;
        }
        catch
        {
            entry.IsClosed = true;
            entry.HasCoreWebView = false;
            await CloseEntryAsync(entry).WaitAsync(TimeSpan.FromSeconds(CloseTimeoutSeconds));
            throw;
        }
    }

    /// <summary>Keeps the window at 1440x960 off-screen at alpha 0 via <c>SW_SHOWNOACTIVATE</c> instead of <c>SW_HIDE</c>.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <returns>True when all required Win32 stealth style, opacity, and position calls succeeded.</returns>
    public static bool ApplyStealthHidden(SessionWindowEntry entry)
    {
        using IDisposable? ephemeralScope = entry.InPrivate ? BeginEphemeralScope() : null;
        if (entry.IsClosed || entry.WindowHandle.IsNull) return false;
        if (!TryGetWindowLongPtr(entry, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, "ApplyStealthHidden", out nint exStyle)) return false;
        if (!TrySetWindowLongPtr(entry, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle | (nint)StealthExStyleFlags, "ApplyStealthHidden")) return false;
        if (!PInvoke.SetLayeredWindowAttributes(entry.WindowHandle, new COLORREF(0), 0, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA))
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] SetLayeredWindowAttributes failed during stealth hide for '{entry.SessionId}' (Win32 error {Marshal.GetLastWin32Error()}).", LogLevel.Warning);
            return false;
        }

        if (!PInvoke.SetWindowPos(entry.WindowHandle, HWND.Null, StealthX, StealthY, StealthWidth, StealthHeight,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED))
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] SetWindowPos failed during stealth hide for '{entry.SessionId}' (Win32 error {Marshal.GetLastWin32Error()}).", LogLevel.Warning);
            return false;
        }

        // ShowWindow returns prior visibility rather than an error status.
        _ = PInvoke.ShowWindow(entry.WindowHandle, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
        entry.IsVisible = false;
        return true;
    }

    /// <summary>Restores the session window onto the visible desktop with full opacity and attempts foreground activation.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <returns>True when opacity, extended style, and window positioning succeeded.</returns>
    public static bool ApplyVisible(SessionWindowEntry entry)
    {
        using IDisposable? ephemeralScope = entry.InPrivate ? BeginEphemeralScope() : null;
        if (entry.IsClosed || entry.WindowHandle.IsNull) return false;
        if (!PInvoke.SetLayeredWindowAttributes(entry.WindowHandle, new COLORREF(0), 255, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA))
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] SetLayeredWindowAttributes failed during show for '{entry.SessionId}' (Win32 error {Marshal.GetLastWin32Error()}).", LogLevel.Warning);
            return false;
        }

        if (!TryGetWindowLongPtr(entry, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, "ApplyVisible", out nint exStyle)) return false;
        if (!TrySetWindowLongPtr(entry, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle & ~(nint)StealthExStyleFlags, "ApplyVisible")) return false;
        if (!PInvoke.SetWindowPos(entry.WindowHandle, HWND.Null, VisibleX, VisibleY, VisibleWidth, VisibleHeight,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW))
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] SetWindowPos failed during show for '{entry.SessionId}' (Win32 error {Marshal.GetLastWin32Error()}).", LogLevel.Warning);
            return false;
        }

        // ShowWindow returns prior visibility rather than an error status.
        _ = PInvoke.ShowWindow(entry.WindowHandle, SHOW_WINDOW_CMD.SW_SHOWNORMAL);
        if (!PInvoke.SetForegroundWindow(entry.WindowHandle))
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] SetForegroundWindow did not activate '{entry.SessionId}' (Win32 error {Marshal.GetLastWin32Error()}).", LogLevel.Warning);
        }

        entry.IsVisible = true;
        return true;
    }

    /// <summary>Navigates an initialized session window to a validated HTTP/HTTPS URL and waits for <c>NavigationCompleted</c>.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <param name="url">Target URL.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Task completing when navigation finishes successfully.</returns>
    public static Task NavigateAsync(SessionWindowEntry entry, string url, CancellationToken ct)
    {
        if (!entry.HasCoreWebView || entry.IsClosed || entry.HostDispatcherQueue is null)
        {
            throw new InvalidOperationException("AI Studio session window is not initialized or is closed.");
        }

        DispatcherQueue queue = entry.HostDispatcherQueue;
        string validatedUrl = ResolveTargetUrl(url);
        return RunOnDispatcherAsync(queue, async () =>
        {
            CoreWebView2 core = entry.WebView?.CoreWebView2
                ?? throw new InvalidOperationException("AI Studio session CoreWebView2 instance is unavailable.");
            TaskCompletionSource<(bool IsSuccess, CoreWebView2WebErrorStatus Status)> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ulong? navigationId = null;
            void OnStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args) { navigationId ??= args.NavigationId; }
            void OnCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
            {
                if (navigationId is null || args.NavigationId == navigationId.Value) completion.TrySetResult((args.IsSuccess, args.WebErrorStatus));
            }
            void OnClosed(object sender, WindowEventArgs args) =>
                completion.TrySetException(new InvalidOperationException("AI Studio session window closed during navigation."));

            Microsoft.UI.Xaml.Window? window = entry.Window;
            core.NavigationStarting += OnStarting;
            core.NavigationCompleted += OnCompleted;
            if (window is not null) window.Closed += OnClosed;
            try
            {
                core.Navigate(validatedUrl);
                (bool isSuccess, CoreWebView2WebErrorStatus status) = await completion.Task.WaitAsync(ct);
                entry.CurrentUrl = string.IsNullOrWhiteSpace(core.Source) ? validatedUrl : core.Source;
                if (!isSuccess) throw new InvalidOperationException($"Navigation to '{validatedUrl}' failed: {status}.");
                return true;
            }
            finally
            {
                void Detach()
                {
                    core.NavigationStarting -= OnStarting;
                    core.NavigationCompleted -= OnCompleted;
                    if (window is not null) window.Closed -= OnClosed;
                }
                if (queue.HasThreadAccess) Detach();
                else _ = queue.TryEnqueue(Detach);
            }
        }, ct, entry.InPrivate).WaitAsync(ct);
    }

    /// <summary>Invokes a Chrome DevTools Protocol method against the session window's <c>CoreWebView2</c> on its UI dispatcher.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <param name="methodName">CDP domain.method name.</param>
    /// <param name="parametersJson">JSON parameters object string.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Raw JSON response string from Chromium.</returns>
    public static Task<string> CallCdpAsync(SessionWindowEntry entry, string methodName, string parametersJson, CancellationToken ct)
    {
        if (!entry.HasCoreWebView || entry.IsClosed || entry.HostDispatcherQueue is null)
        {
            throw new InvalidOperationException("AI Studio session CoreWebView2 is not initialized.");
        }

        return RunOnDispatcherAsync(entry.HostDispatcherQueue, async () =>
        {
            CoreWebView2 core = entry.WebView?.CoreWebView2
                ?? throw new InvalidOperationException("AI Studio session CoreWebView2 instance is unavailable.");
            return await core.CallDevToolsProtocolMethodAsync(methodName, parametersJson).AsTask().WaitAsync(ct);
        }, ct, entry.InPrivate).WaitAsync(ct);
    }

    /// <summary>Evaluates JavaScript through CDP <c>Runtime.evaluate</c>, throwing on CDP errors or JavaScript exceptions.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <param name="jsExpression">JavaScript expression to evaluate.</param>
    /// <param name="awaitPromise">Whether to await a returned promise.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Decoded string value or JSON text, or null when JavaScript evaluates to undefined/null.</returns>
    public static async Task<string?> EvaluateCdpRuntimeAsync(
        SessionWindowEntry entry,
        string jsExpression,
        bool awaitPromise,
        CancellationToken ct)
    {
        using IDisposable? ephemeralScope = entry.InPrivate ? BeginEphemeralScope() : null;
        string parametersJson = JsonSerializer.Serialize(new { expression = jsExpression, awaitPromise, returnByValue = true, userGesture = true });
        string responseJson = await CallCdpAsync(entry, "Runtime.evaluate", parametersJson, ct).WaitAsync(ct);
        AiStudioCdpUploader.ThrowIfCdpError(responseJson, "Runtime.evaluate");

        using JsonDocument doc = JsonDocument.Parse(responseJson);
        JsonElement root = doc.RootElement;
        if (AiStudioCdpUploader.TryGetCdpExceptionDetails(root, out string? exceptionText))
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] CDP Runtime.evaluate exception on '{entry.SessionId}': {exceptionText}", LogLevel.Warning);
            throw new InvalidOperationException($"CDP Runtime.evaluate exception on '{entry.SessionId}': {exceptionText}");
        }

        if (!root.TryGetProperty("result", out JsonElement result) || !result.TryGetProperty("value", out JsonElement value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.GetRawText()
        };
    }

    /// <summary>Closes the native window on its UI dispatcher with a bounded timeout and logged close errors.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <returns>Task completing once close has been executed or timed out.</returns>
    public static async Task CloseEntryAsync(SessionWindowEntry entry)
    {
        using IDisposable? ephemeralScope = entry.InPrivate ? BeginEphemeralScope() : null;
        entry.IsClosed = true;
        entry.HasCoreWebView = false;
        DispatcherQueue? queue = entry.HostDispatcherQueue;
        if (queue is null || entry.Window is null) return;
        if (queue.HasThreadAccess) { TryCloseWindow(entry.Window, entry.SessionId, entry.InPrivate); return; }

        using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(CloseTimeoutSeconds));
        await RunOnDispatcherAsync(queue, () =>
        {
            TryCloseWindow(entry.Window, entry.SessionId, entry.InPrivate);
            return Task.FromResult(true);
        }, timeoutCts.Token, entry.InPrivate).WaitAsync(timeoutCts.Token);
    }

    /// <summary>Runs an asynchronous delegate on the supplied WinUI <see cref="DispatcherQueue"/> with cancellation enforcement.</summary>
    /// <typeparam name="T">Result type returned by <paramref name="action"/>.</typeparam>
    /// <param name="queue">Target dispatcher queue.</param>
    /// <param name="action">Asynchronous callback to invoke on the queue thread.</param>
    /// <param name="ct">Optional cancellation token applied with <c>WaitAsync</c>.</param>
    /// <param name="isEphemeral">When true, suppresses disk logs inside the queued dispatcher callback.</param>
    /// <returns>Result produced by <paramref name="action"/>.</returns>
    public static Task<T> RunOnDispatcherAsync<T>(DispatcherQueue queue, Func<Task<T>> action, CancellationToken ct = default, bool isEphemeral = false)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<T>(ct);
        if (queue.HasThreadAccess)
        {
            using IDisposable? scope = isEphemeral ? BeginEphemeralScope() : null;
            return ct.CanBeCanceled ? action().WaitAsync(ct) : action();
        }

        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool enqueued = queue.TryEnqueue(async () =>
        {
            using IDisposable? scope = isEphemeral ? BeginEphemeralScope() : null;
            if (ct.IsCancellationRequested) { tcs.TrySetCanceled(ct); return; }
            try
            {
                T result = ct.CanBeCanceled ? await action().WaitAsync(ct) : await action();
                tcs.TrySetResult(result);
            }
            catch (OperationCanceledException oce)
            {
                tcs.TrySetCanceled(oce.CancellationToken.CanBeCanceled ? oce.CancellationToken : ct);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!enqueued) tcs.TrySetException(new InvalidOperationException("Failed to enqueue work onto the WinUI dispatcher queue."));
        return ct.CanBeCanceled ? tcs.Task.WaitAsync(ct) : tcs.Task;
    }

    /// <summary>Validates an AI Studio startup URL and falls back to <c>new_chat</c> when blank or invalid.</summary>
    /// <param name="candidateUrl">Candidate URL string.</param>
    /// <returns>Validated HTTP/HTTPS URL string.</returns>
    public static string ResolveTargetUrl(string? candidateUrl) =>
        !string.IsNullOrWhiteSpace(candidateUrl) &&
        Uri.TryCreate(candidateUrl.Trim(), UriKind.Absolute, out Uri? uri) &&
        (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            ? uri.AbsoluteUri
            : DefaultAiStudioUrl;

    static SessionWindowEntry CreateWindowEntryOnUiThread(
        string sessionId,
        bool inPrivate,
        BrowserIdentityProfile profile,
        string targetUrl,
        DispatcherQueue uiQueue,
        Action<SessionWindowEntry> onClosed)
    {
        string shortId = sessionId.Length > 8 ? sessionId[..8] : sessionId;
        WebView2 webView = new()
        {
            HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch,
            VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Stretch
        };
        Microsoft.UI.Xaml.Window window = new()
        {
            Title = $"{AppConstants.ApplicationName} - AI Studio ({shortId})",
            Content = webView
        };

        HWND hwnd = new(WindowNative.GetWindowHandle(window));
        SessionWindowEntry entry = new()
        {
            SessionId = sessionId,
            InPrivate = inPrivate,
            HostDispatcherQueue = uiQueue,
            Window = window,
            WebView = webView,
            WindowHandle = hwnd,
            CurrentUrl = targetUrl,
            BrowserIdentityId = profile.Id
        };

        AppWindow? appWindow = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow((nint)hwnd));
        if (appWindow is null)
        {
            TryCloseWindow(window, sessionId, inPrivate);
            throw new InvalidOperationException($"AppWindow could not be retrieved for AI Studio session '{sessionId}'.");
        }

        appWindow.Resize(new SizeInt32(StealthWidth, StealthHeight));
        if (!ApplyStealthHidden(entry))
        {
            TryCloseWindow(window, sessionId, inPrivate);
            throw new InvalidOperationException($"Failed to apply initial stealth window state for AI Studio session '{sessionId}'.");
        }

        window.Closed += (_, _) => { entry.IsClosed = true; entry.HasCoreWebView = false; onClosed(entry); };
        return entry;
    }

    static async Task<bool> ConfigureInitializedCoreAsync(SessionWindowEntry entry, BrowserIdentityProfile profile, string targetUrl, CancellationToken ct)
    {
        CoreWebView2 core = entry.WebView?.CoreWebView2
            ?? throw new InvalidOperationException("CoreWebView2 did not initialize for AI Studio session window.");
        entry.HasCoreWebView = true;
        WireCoreWebViewEvents(entry, core);
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = true;

        string overrideJson = BrowserIdentityCatalog.BuildCdpOverrideJson(profile);
        string overrideResponse = await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", overrideJson).AsTask().WaitAsync(ct);
        AiStudioCdpUploader.ThrowIfCdpError(overrideResponse, "Emulation.setUserAgentOverride");
        _ = await core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", """{"enabled":true}""").AsTask().WaitAsync(ct);
        core.Navigate(targetUrl);
        if (Settings.AiStudioShowWindowByDefault.Value) _ = ApplyVisible(entry);
        return true;
    }

    static bool TryGetWindowLongPtr(SessionWindowEntry entry, WINDOW_LONG_PTR_INDEX index, string context, out nint value)
    {
        Marshal.SetLastPInvokeError(0);
        value = PInvoke.GetWindowLongPtr(entry.WindowHandle, index);
        int error = Marshal.GetLastWin32Error();
        if (value == 0 && error != 0)
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] GetWindowLongPtr failed during {context} for '{entry.SessionId}' (Win32 error {error}).", LogLevel.Warning);
            return false;
        }

        return true;
    }

    static bool TrySetWindowLongPtr(SessionWindowEntry entry, WINDOW_LONG_PTR_INDEX index, nint value, string context)
    {
        Marshal.SetLastPInvokeError(0);
        nint previous = PInvoke.SetWindowLongPtr(entry.WindowHandle, index, value);
        int error = Marshal.GetLastWin32Error();
        if (previous == 0 && error != 0)
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] SetWindowLongPtr failed during {context} for '{entry.SessionId}' (Win32 error {error}).", LogLevel.Warning);
            return false;
        }

        return true;
    }

    static void TryCloseWindow(Microsoft.UI.Xaml.Window? window, string sessionId, bool inPrivate)
    {
        if (window is null) return;
        try { window.Close(); }
        catch (Exception ex) { LogForSession(inPrivate, $"[AiStudioSessionWindow] Failed closing window for '{sessionId}': {ex.Message}", LogLevel.Warning); }
    }

    static void LogForSession(bool inPrivate, string message, LogLevel? level = null)
    {
        using IDisposable? scope = inPrivate ? BeginEphemeralScope() : null;
        Log(message, level, isRun: IsLogEnabled);
    }

    static void WireCoreWebViewEvents(SessionWindowEntry entry, CoreWebView2 core)
    {
        core.SourceChanged += (_, _) => HandleUrlUpdated(entry, core.Source);
        core.HistoryChanged += (_, _) => HandleUrlUpdated(entry, core.Source);
        core.NavigationCompleted += (sender, args) =>
        {
            using IDisposable? ephemeralScope = entry.InPrivate ? BeginEphemeralScope() : null;
            HandleUrlUpdated(entry, core.Source);
            if (!args.IsSuccess)
            {
                AiStudioBrowserBridge.RaiseStatusChanged(
                    new AiStudioBridgeStatus(true, false, entry.CurrentUrl, entry.IsVisible, entry.BrowserIdentityId, $"Navigation error: {args.WebErrorStatus}."));
                return;
            }

            _ = RefreshAuthStatusAfterNavigationAsync(entry);
        };
    }

    static async Task RefreshAuthStatusAfterNavigationAsync(SessionWindowEntry entry)
    {
        using IDisposable? ephemeralScope = entry.InPrivate ? BeginEphemeralScope() : null;
        try
        {
            using CancellationTokenSource timeoutCts = new(TimeSpan.FromSeconds(NavigationAuthCheckTimeoutSeconds));
            _ = await AiStudioWebViewHost.GetStatusAsync(entry.SessionId, timeoutCts.Token).WaitAsync(timeoutCts.Token);
        }
        catch (Exception ex)
        {
            LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] Post-navigation DOM auth check failed for '{entry.SessionId}': {ex.Message}", LogLevel.Warning);
        }
    }

    static void HandleUrlUpdated(SessionWindowEntry entry, string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl)) return;
        entry.CurrentUrl = rawUrl;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri)) return;

        bool isAiStudioPromptUrl = uri.Host.Equals("aistudio.google.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith("/prompts/", StringComparison.OrdinalIgnoreCase);
        if (!isAiStudioPromptUrl || string.Equals(entry.LastBroadcastPromptUrl, rawUrl, StringComparison.Ordinal)) return;

        using IDisposable? ephemeralScope = entry.InPrivate ? BeginEphemeralScope() : null;
        entry.LastBroadcastPromptUrl = rawUrl;
        AiStudioBrowserBridge.RaiseSessionPromptUrlChanged(entry.SessionId, rawUrl);
        LogForSession(entry.InPrivate, $"[AiStudioSessionWindow] Session '{entry.SessionId}' prompt URL changed: '{rawUrl}'.");
    }
}
#endif
