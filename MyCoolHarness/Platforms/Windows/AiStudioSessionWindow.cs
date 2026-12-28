#if WINDOWS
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
    const string DefaultAiStudioUrl = "https://aistudio.google.com/prompts/new_chat";

    const WINDOW_EX_STYLE StealthExStyleFlags =
        WINDOW_EX_STYLE.WS_EX_TOOLWINDOW |
        WINDOW_EX_STYLE.WS_EX_NOACTIVATE |
        WINDOW_EX_STYLE.WS_EX_TRANSPARENT |
        WINDOW_EX_STYLE.WS_EX_LAYERED;

    /// <summary>Creates a lazy WinUI 3 window and initializes its WebView2 against the shared environment on the UI dispatcher.</summary>
    /// <param name="sessionId">Harness session identifier.</param>
    /// <param name="initialUrl">Optional AI Studio prompt URL to open.</param>
    /// <param name="inPrivate">Whether to isolate cookies and storage in InPrivate mode.</param>
    /// <param name="sharedEnvironment">Shared <c>CoreWebView2Environment</c> bound to the persistent AI Studio profile directory.</param>
    /// <param name="uiQueue">Main WinUI 3 dispatcher queue.</param>
    /// <param name="onClosed">Callback invoked when the window closes.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The initialized <see cref="SessionWindowEntry"/>.</returns>
    public static Task<SessionWindowEntry> CreateAndInitializeAsync(
        string sessionId,
        string? initialUrl,
        bool inPrivate,
        CoreWebView2Environment sharedEnvironment,
        DispatcherQueue uiQueue,
        Action<SessionWindowEntry> onClosed,
        CancellationToken ct) =>
        RunOnDispatcherAsync(uiQueue, async () =>
        {
            BrowserIdentityProfile profile = BrowserIdentityCatalog.GetById(Settings.AiStudioBrowserIdentity.Value);
            string targetUrl = ResolveTargetUrl(initialUrl);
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

            WindowId windowId = Win32Interop.GetWindowIdFromWindow((nint)hwnd);
            AppWindow appWindow = AppWindow.GetFromWindowId(windowId);
            appWindow.Resize(new SizeInt32(StealthWidth, StealthHeight));

            // Hide off-screen with SW_SHOWNOACTIVATE before initializing so virtual-scroll stays active and nothing flashes.
            ApplyStealthHidden(entry);

            window.Closed += (_, _) =>
            {
                entry.IsClosed = true;
                entry.HasCoreWebView = false;
                onClosed(entry);
            };

            CoreWebView2ControllerOptions controllerOptions = sharedEnvironment.CreateCoreWebView2ControllerOptions();
            if (inPrivate)
            {
                controllerOptions.IsInPrivateModeEnabled = true;
            }

            await webView.EnsureCoreWebView2Async(sharedEnvironment, controllerOptions).AsTask().WaitAsync(ct);
            CoreWebView2? core = webView.CoreWebView2;
            if (core is null)
            {
                throw new InvalidOperationException("CoreWebView2 did not initialize for AI Studio session window.");
            }

            entry.HasCoreWebView = true;
            WireCoreWebViewEvents(entry, core);
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDefaultContextMenusEnabled = true;

            string overrideJson = BrowserIdentityCatalog.BuildCdpOverrideJson(profile);
            await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", overrideJson).AsTask().WaitAsync(ct);
            core.Navigate(targetUrl);

            if (Settings.AiStudioShowWindowByDefault.Value)
            {
                ApplyVisible(entry);
            }

            Log($"[AiStudioSessionWindow] Created session '{sessionId}' (inPrivate={inPrivate}, identity={profile.Id}, url='{targetUrl}').", isRun: IsLogEnabled);
            return entry;
        }, ct);

    /// <summary>Keeps the window at 1440x960 off-screen at alpha 0 via <c>SW_SHOWNOACTIVATE</c> instead of <c>SW_HIDE</c>.</summary>
    /// <param name="entry">Target session window entry.</param>
    public static void ApplyStealthHidden(SessionWindowEntry entry)
    {
        if (entry.IsClosed || entry.WindowHandle.IsNull)
        {
            return;
        }

        nint exStyle = PInvoke.GetWindowLongPtr(entry.WindowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLongPtr(entry.WindowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle | (nint)StealthExStyleFlags);
        PInvoke.SetLayeredWindowAttributes(entry.WindowHandle, new COLORREF(0), 0, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        PInvoke.SetWindowPos(
            entry.WindowHandle,
            HWND.Null,
            StealthX,
            StealthY,
            StealthWidth,
            StealthHeight,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED);
        PInvoke.ShowWindow(entry.WindowHandle, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
        entry.IsVisible = false;
    }

    /// <summary>Restores the session window onto the visible desktop with full opacity and brings it to the foreground.</summary>
    /// <param name="entry">Target session window entry.</param>
    public static void ApplyVisible(SessionWindowEntry entry)
    {
        if (entry.IsClosed || entry.WindowHandle.IsNull)
        {
            return;
        }

        PInvoke.SetLayeredWindowAttributes(entry.WindowHandle, new COLORREF(0), 255, LAYERED_WINDOW_ATTRIBUTES_FLAGS.LWA_ALPHA);
        nint exStyle = PInvoke.GetWindowLongPtr(entry.WindowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLongPtr(entry.WindowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle & ~(nint)StealthExStyleFlags);
        PInvoke.SetWindowPos(
            entry.WindowHandle,
            HWND.Null,
            VisibleX,
            VisibleY,
            VisibleWidth,
            VisibleHeight,
            SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
        PInvoke.ShowWindow(entry.WindowHandle, SHOW_WINDOW_CMD.SW_SHOWNORMAL);
        PInvoke.SetForegroundWindow(entry.WindowHandle);
        entry.IsVisible = true;
    }

    /// <summary>Navigates an initialized session window to a validated HTTP or HTTPS URL on its UI dispatcher.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <param name="url">Target URL.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Task completing once navigation starts.</returns>
    public static Task NavigateAsync(SessionWindowEntry entry, string url, CancellationToken ct)
    {
        if (!entry.HasCoreWebView || entry.IsClosed || entry.HostDispatcherQueue is null)
        {
            return Task.CompletedTask;
        }

        string validatedUrl = ResolveTargetUrl(url);
        return RunOnDispatcherAsync(entry.HostDispatcherQueue, () =>
        {
            CoreWebView2? core = entry.WebView?.CoreWebView2;
            if (core is not null)
            {
                core.Navigate(validatedUrl);
                entry.CurrentUrl = validatedUrl;
            }

            return Task.FromResult(true);
        }, ct);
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
            CoreWebView2? core = entry.WebView?.CoreWebView2
                ?? throw new InvalidOperationException("AI Studio session CoreWebView2 instance is unavailable.");
            return await core.CallDevToolsProtocolMethodAsync(methodName, parametersJson).AsTask().WaitAsync(ct);
        }, ct);
    }

    /// <summary>Evaluates JavaScript through CDP <c>Runtime.evaluate</c> with promise awaiting and user-gesture semantics enabled.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <param name="jsExpression">JavaScript expression to evaluate.</param>
    /// <param name="awaitPromise">Whether to await a returned promise.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Decoded string value or JSON text, or null on undefined/null/exception.</returns>
    public static async Task<string?> EvaluateCdpRuntimeAsync(
        SessionWindowEntry entry,
        string jsExpression,
        bool awaitPromise,
        CancellationToken ct)
    {
        string parametersJson = JsonSerializer.Serialize(new
        {
            expression = jsExpression,
            awaitPromise,
            returnByValue = true,
            userGesture = true
        });
        string responseJson = await CallCdpAsync(entry, "Runtime.evaluate", parametersJson, ct);
        using JsonDocument doc = JsonDocument.Parse(responseJson);
        JsonElement root = doc.RootElement;

        if (root.TryGetProperty("exceptionDetails", out JsonElement exceptionDetails))
        {
            string exceptionText = exceptionDetails.TryGetProperty("text", out JsonElement textProp)
                ? textProp.GetString() ?? "JavaScript exception"
                : "JavaScript exception";
            Log($"[AiStudioSessionWindow] CDP Runtime.evaluate exception on '{entry.SessionId}': {exceptionText}", LogLevel.Warning, isRun: IsLogEnabled);
            return null;
        }

        if (!root.TryGetProperty("result", out JsonElement result) ||
            !result.TryGetProperty("value", out JsonElement value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.GetRawText()
        };
    }

    /// <summary>Closes the native window synchronously when called on its UI dispatcher, or via queued dispatch otherwise.</summary>
    /// <param name="entry">Target session window entry.</param>
    /// <returns>Task completing once close has been issued.</returns>
    public static Task CloseEntryAsync(SessionWindowEntry entry)
    {
        entry.IsClosed = true;
        entry.HasCoreWebView = false;
        DispatcherQueue? queue = entry.HostDispatcherQueue;
        if (queue is null || entry.Window is null)
        {
            return Task.CompletedTask;
        }

        if (queue.HasThreadAccess)
        {
            try { entry.Window.Close(); } catch { }
            return Task.CompletedTask;
        }

        return RunOnDispatcherAsync(queue, () =>
        {
            try { entry.Window?.Close(); } catch { }
            return Task.FromResult(true);
        });
    }

    /// <summary>Runs an asynchronous delegate on the supplied WinUI <see cref="DispatcherQueue"/> with cancellation enforcement.</summary>
    /// <typeparam name="T">Result type returned by <paramref name="action"/>.</typeparam>
    /// <param name="queue">Target dispatcher queue.</param>
    /// <param name="action">Asynchronous callback to invoke on the queue thread.</param>
    /// <param name="ct">Optional cancellation token applied with <c>WaitAsync</c>.</param>
    /// <returns>Result produced by <paramref name="action"/>.</returns>
    public static Task<T> RunOnDispatcherAsync<T>(DispatcherQueue queue, Func<Task<T>> action, CancellationToken ct = default)
    {
        if (ct.IsCancellationRequested)
        {
            return Task.FromCanceled<T>(ct);
        }

        if (queue.HasThreadAccess)
        {
            return ct.CanBeCanceled ? action().WaitAsync(ct) : action();
        }

        TaskCompletionSource<T> tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool enqueued = queue.TryEnqueue(async () =>
        {
            if (ct.IsCancellationRequested)
            {
                tcs.TrySetCanceled(ct);
                return;
            }

            try
            {
                T result = await action();
                tcs.TrySetResult(result);
            }
            catch (OperationCanceledException oce)
            {
                tcs.TrySetCanceled(oce.CancellationToken);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });

        if (!enqueued)
        {
            tcs.TrySetException(new InvalidOperationException("Failed to enqueue work onto the WinUI dispatcher queue."));
        }

        return ct.CanBeCanceled ? tcs.Task.WaitAsync(ct) : tcs.Task;
    }

    /// <summary>Validates an AI Studio startup URL and falls back to <c>new_chat</c> when blank or invalid.</summary>
    /// <param name="candidateUrl">Candidate URL string.</param>
    /// <returns>Validated HTTP/HTTPS URL string.</returns>
    public static string ResolveTargetUrl(string? candidateUrl)
    {
        if (!string.IsNullOrWhiteSpace(candidateUrl) &&
            Uri.TryCreate(candidateUrl.Trim(), UriKind.Absolute, out Uri? uri) &&
            (uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
             uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)))
        {
            return uri.AbsoluteUri;
        }

        return DefaultAiStudioUrl;
    }

    static void WireCoreWebViewEvents(SessionWindowEntry entry, CoreWebView2 core)
    {
        core.SourceChanged += (_, _) => HandleUrlUpdated(entry, core.Source);
        core.HistoryChanged += (_, _) => HandleUrlUpdated(entry, core.Source);
        core.NavigationCompleted += (_, args) =>
        {
            HandleUrlUpdated(entry, core.Source);
            bool authenticated = IsLikelyAuthenticatedUrl(entry.CurrentUrl);
            string detail = args.IsSuccess ? "Navigation completed." : $"Navigation error: {args.WebErrorStatus}.";
            AiStudioBrowserBridge.RaiseStatusChanged(
                new AiStudioBridgeStatus(true, authenticated, entry.CurrentUrl, entry.IsVisible, entry.BrowserIdentityId, detail));
        };
    }

    static void HandleUrlUpdated(SessionWindowEntry entry, string? rawUrl)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return;
        }

        entry.CurrentUrl = rawUrl;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out Uri? uri))
        {
            return;
        }

        bool isAiStudioPromptUrl =
            uri.Host.Equals("aistudio.google.com", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsolutePath.StartsWith("/prompts/", StringComparison.OrdinalIgnoreCase);
        if (!isAiStudioPromptUrl || string.Equals(entry.LastBroadcastPromptUrl, rawUrl, StringComparison.Ordinal))
        {
            return;
        }

        entry.LastBroadcastPromptUrl = rawUrl;
        AiStudioBrowserBridge.RaiseSessionPromptUrlChanged(entry.SessionId, rawUrl);
        Log($"[AiStudioSessionWindow] Session '{entry.SessionId}' prompt URL changed: '{rawUrl}'.", isRun: IsLogEnabled);
    }

    static bool IsLikelyAuthenticatedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) &&
        uri.Host.Equals("aistudio.google.com", StringComparison.OrdinalIgnoreCase) &&
        uri.AbsolutePath.StartsWith("/prompts/", StringComparison.OrdinalIgnoreCase);
}
#endif
