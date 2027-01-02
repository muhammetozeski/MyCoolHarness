#if WINDOWS
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using static MyCoolHarness.MainProject.zTests.Logger;

namespace MyCoolHarness.Platforms.Windows;

/// <summary>Runs an optional loopback-only HTTP debug bridge on <c>127.0.0.1:&lt;port&gt;</c> that drives the main Blazor WebView2 via CDP.</summary>
internal sealed class DebugApiServer : IDisposable
{
    const bool IsLogEnabled = true;
    const string DebugApiFlag = "--debug-api";
    const string NoActivateFlag = "--no-activate";
    const int MinPort = 1024, MaxPort = 65535, RequestTimeoutSeconds = 15, CaptureTimeoutSeconds = 20, ShutdownWaitSeconds = 3;
    const int MaxRequestBodyBytes = 64 * 1024;
    const SET_WINDOW_POS_FLAGS NoActivateBottomFlags =
        SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;

    static readonly HWND HwndBottom = new(1);
    static readonly bool IsNoActivateEnabled = HasNoActivateFlag(Environment.GetCommandLineArgs());
    static DebugApiServer? ActiveInstance;
    readonly HttpListener _listener = new();
    readonly CancellationTokenSource _shutdownCts = new();
    readonly int _port;
    Task? _acceptLoopTask;
    int _disposed;

    /// <summary>Creates a loopback HTTP server bound to <c>http://127.0.0.1:&lt;port&gt;/</c>.</summary>
    /// <param name="port">TCP port in the range 1024..65535.</param>
    public DebugApiServer(int port)
    {
        if (port is < MinPort or > MaxPort)
            throw new ArgumentOutOfRangeException(nameof(port), port, $"Port must be between {MinPort} and {MaxPort}.");
        _port = port;
        _listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
    }

    /// <summary>Parses <c>--debug-api &lt;port&gt;</c> or <c>--debug-api=&lt;port&gt;</c> and validates port bounds.</summary>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="port">Parsed valid port when returning true; otherwise 0.</param>
    /// <returns>True only when an explicit valid port between 1024 and 65535 was provided.</returns>
    public static bool TryParsePortFromCommandLine(string[] args, out int port)
    {
        port = 0;
        if (args is null) return false;
        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            string? valueText = arg.Equals(DebugApiFlag, StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length
                ? args[index + 1]
                : (arg.StartsWith(DebugApiFlag + "=", StringComparison.OrdinalIgnoreCase) ? arg[(DebugApiFlag.Length + 1)..] : null);
            if (valueText is not null &&
                int.TryParse(valueText, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) &&
                parsed is >= MinPort and <= MaxPort)
            {
                port = parsed;
                return true;
            }
        }
        return false;
    }

    /// <summary>Checks whether the command line includes <c>--no-activate</c>.</summary>
    /// <param name="args">Command-line arguments.</param>
    /// <returns>True when <c>--no-activate</c> is present.</returns>
    public static bool HasNoActivateFlag(string[] args) =>
        args is not null && args.Any(static arg => string.Equals(arg, NoActivateFlag, StringComparison.OrdinalIgnoreCase));

    /// <summary>Starts the loopback server only when <c>--debug-api &lt;port&gt;</c> is explicitly present on the command line.</summary>
    /// <param name="args">Process command-line arguments.</param>
    /// <returns>The running server instance, or null when the flag is absent or startup fails.</returns>
    public static DebugApiServer? TryStartFromCommandLine(string[] args)
    {
        if (!TryParsePortFromCommandLine(args, out int port)) return null;
        if (ActiveInstance is not null) return ActiveInstance;
        DebugApiServer server = new(port);
        try
        {
            server.Start();
            ActiveInstance = server;
            return server;
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
            Log($"[DebugApiServer] Failed starting loopback server on 127.0.0.1:{port}: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            server.Dispose();
            return null;
        }
    }

    /// <summary>Disposes the active process server instance if one was started.</summary>
    public static void StopActive() => Interlocked.Exchange(ref ActiveInstance, null)?.Dispose();

    /// <summary>Positions the main window normally, or keeps it non-activated at <c>HWND_BOTTOM</c> under <c>--no-activate</c>.</summary>
    /// <param name="hwnd">Main window handle.</param>
    /// <param name="workArea">Target display work area rectangle.</param>
    /// <param name="defaultFlags">Window positioning flags used during normal interactive startup.</param>
    internal static void ApplyWindowPosition(HWND hwnd, RectInt32 workArea, SET_WINDOW_POS_FLAGS defaultFlags)
    {
        if (!IsNoActivateEnabled)
        {
            PInvoke.SetWindowPos(hwnd, HWND.Null, workArea.X, workArea.Y, workArea.Width, workArea.Height, defaultFlags);
            return;
        }
        PInvoke.SetWindowPos(hwnd, HwndBottom, workArea.X, workArea.Y, workArea.Width, workArea.Height,
            SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
        _ = PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
    }

    /// <summary>Moves the window to <c>HWND_BOTTOM</c> without activation when <c>--no-activate</c> is enabled.</summary>
    /// <param name="hwnd">Main window handle.</param>
    internal static void PushWindowToBottom(HWND hwnd)
    {
        if (!IsNoActivateEnabled || hwnd.IsNull) return;
        PInvoke.SetWindowPos(hwnd, HwndBottom, 0, 0, 0, 0, NoActivateBottomFlags);
        _ = PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
    }

    /// <summary>Begins listening on <c>http://127.0.0.1:&lt;port&gt;/</c> and launches the background accept loop.</summary>
    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0 || _listener.IsListening) return;
        _listener.Start();
        _acceptLoopTask = Task.Run(() => AcceptLoopAsync(_shutdownCts.Token), _shutdownCts.Token);
        Log($"[DebugApiServer] Listening on http://127.0.0.1:{_port}/.", isRun: IsLogEnabled);
    }

    /// <summary>Stops accepting requests, closes the listener socket, and releases cancellation resources.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (ReferenceEquals(ActiveInstance, this)) ActiveInstance = null;
        _shutdownCts.Cancel();
        try { _listener.Stop(); }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException)
        {
            Log($"[DebugApiServer] Stop warning on port {_port}: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }
        _listener.Close();
        if (_acceptLoopTask is not null)
        {
            try { _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(ShutdownWaitSeconds)).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is OperationCanceledException or TimeoutException or HttpListenerException or ObjectDisposedException)
            {
                Log($"[DebugApiServer] Accept loop ended during dispose: {ex.GetType().Name}.", isRun: IsLogEnabled);
            }
        }
        _shutdownCts.Dispose();
        Log($"[DebugApiServer] Disposed listener on port {_port}.", isRun: IsLogEnabled);
    }

    async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync().WaitAsync(ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { break; }
            _ = HandleRequestSafeAsync(context, ct);
        }
    }

    static async Task HandleRequestSafeAsync(HttpListenerContext context, CancellationToken serverCt)
    {
        using CancellationTokenSource reqCts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
        reqCts.CancelAfter(TimeSpan.FromSeconds(CaptureTimeoutSeconds));
        try { await RouteRequestAsync(context, reqCts.Token).WaitAsync(reqCts.Token); }
        catch (OperationCanceledException)
        {
            await TryWriteJsonAsync(context.Response, 504, new { ok = false, error = "Request timed out or canceled." }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Log($"[DebugApiServer] Request '{context.Request.HttpMethod} {context.Request.Url?.AbsolutePath}' failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            await TryWriteJsonAsync(context.Response, 500, new { ok = false, error = ex.Message }, CancellationToken.None);
        }
        finally
        {
            try { context.Response.Close(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                Log($"[DebugApiServer] Response close warning: {ex.Message}", LogLevel.Debug, isRun: IsLogEnabled);
            }
        }
    }

    static Task RouteRequestAsync(HttpListenerContext context, CancellationToken ct) =>
        (context.Request.HttpMethod.ToUpperInvariant(), context.Request.Url?.AbsolutePath ?? "/") switch
        {
            ("GET", "/health") => WriteJsonAsync(context.Response, 200, new { ok = true, webViewReady = FramelessWindowHost.MainWebViewReady, pid = Environment.ProcessId }, ct),
            ("POST", "/dom/rect") => HandleDomRectAsync(context, ct),
            ("POST", "/dom/eval") => HandleDomEvalAsync(context, ct),
            ("POST", "/input/click") => HandleClickAsync(context, ct),
            ("POST", "/input/key") => HandleKeyAsync(context, ct),
            ("POST", "/dom/scroll") => HandleScrollAsync(context, ct),
            ("POST", "/capture") => HandleCaptureAsync(context, ct),
            var (method, path) => WriteJsonAsync(context.Response, 404, new { ok = false, error = $"Unknown endpoint: {method} {path}" }, ct)
        };

    static async Task HandleDomEvalAsync(HttpListenerContext context, CancellationToken ct)
    {
        using JsonDocument body = await ReadJsonBodyAsync(context.Request, ct);
        string? expression = GetString(body.RootElement, "expression");
        if (string.IsNullOrWhiteSpace(expression)) { await WriteJsonAsync(context.Response, 400, new { ok = false, error = "Specify 'expression'." }, ct); return; }
        bool awaitPromise = GetBool(body.RootElement, "awaitPromise");
        JsonElement? result = await EvaluateMainJsValueAsync(expression, awaitPromise, ct);
        await WriteJsonAsync(context.Response, 200, new { ok = true, result }, ct);
    }

    static async Task HandleDomRectAsync(HttpListenerContext context, CancellationToken ct)
    {
        using JsonDocument body = await ReadJsonBodyAsync(context.Request, ct);
        ElementRect? rect = await ResolveElementRectAsync(GetString(body.RootElement, "selector"), GetString(body.RootElement, "textContains"), ct);
        if (rect is null) { await WriteJsonAsync(context.Response, 404, new { ok = false, error = "Element not found." }, ct); return; }
        await WriteJsonAsync(context.Response, 200, new { ok = true, x = rect.X, y = rect.Y, width = rect.Width, height = rect.Height, text = rect.Text }, ct);
    }

    static async Task HandleClickAsync(HttpListenerContext context, CancellationToken ct)
    {
        using JsonDocument body = await ReadJsonBodyAsync(context.Request, ct);
        double? x = GetDouble(body.RootElement, "x"), y = GetDouble(body.RootElement, "y");
        if (x is null || y is null)
        {
            ElementRect? rect = await ResolveElementRectAsync(GetString(body.RootElement, "selector"), GetString(body.RootElement, "textContains"), ct);
            if (rect is null) { await WriteJsonAsync(context.Response, 404, new { ok = false, error = "Click target not found." }, ct); return; }
            (x, y) = (rect.X, rect.Y);
        }
        await CallMainCdpAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseMoved", x = x.Value, y = y.Value, button = "none", buttons = 0, clickCount = 0 }), ct);
        await CallMainCdpAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mousePressed", x = x.Value, y = y.Value, button = "left", buttons = 1, clickCount = 1 }), ct);
        await CallMainCdpAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseReleased", x = x.Value, y = y.Value, button = "left", buttons = 0, clickCount = 1 }), ct);
        await WriteJsonAsync(context.Response, 200, new { ok = true, x = x.Value, y = y.Value }, ct);
    }

    static async Task HandleKeyAsync(HttpListenerContext context, CancellationToken ct)
    {
        using JsonDocument body = await ReadJsonBodyAsync(context.Request, ct);
        bool clear = GetBool(body.RootElement, "clear");
        string? key = GetString(body.RootElement, "key"), text = GetString(body.RootElement, "text"), code = GetString(body.RootElement, "code");
        if (clear)
        {
            const string clearActiveJs = """
                (() => {
                    const el = document.activeElement;
                    if (!el || (el.tagName !== 'INPUT' && el.tagName !== 'TEXTAREA')) return false;
                    const proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                    const setter = Object.getOwnPropertyDescriptor(proto, 'value')?.set;
                    if (setter) setter.call(el, '');
                    else el.value = '';
                    el.dispatchEvent(new InputEvent('input', { bubbles: true }));
                    el.dispatchEvent(new Event('change', { bubbles: true }));
                    return true;
                })()
                """;
            _ = await EvaluateMainJsAsync(clearActiveJs, ct);
        }

        if (!string.IsNullOrEmpty(text))
        {
            _ = await CallMainCdpAsync("Input.insertText", JsonSerializer.Serialize(new { text }), ct);
            if (!string.IsNullOrEmpty(key)) await DispatchSingleKeyAsync(key, code, null, ct);
            await WriteJsonAsync(context.Response, 200, new { ok = true, mode = string.IsNullOrEmpty(key) ? "insertText" : "insertText+keyEvent", cleared = clear }, ct);
            return;
        }

        if (!string.IsNullOrEmpty(key))
        {
            await DispatchSingleKeyAsync(key, code, null, ct);
            await WriteJsonAsync(context.Response, 200, new { ok = true, mode = "keyEvent", cleared = clear }, ct);
            return;
        }

        if (clear)
        {
            await WriteJsonAsync(context.Response, 200, new { ok = true, mode = "clear", cleared = true }, ct);
            return;
        }

        await WriteJsonAsync(context.Response, 400, new { ok = false, error = "Specify 'key', 'text', or 'clear'." }, ct);
    }

    static async Task HandleScrollAsync(HttpListenerContext context, CancellationToken ct)
    {
        using JsonDocument body = await ReadJsonBodyAsync(context.Request, ct);
        string selector = GetString(body.RootElement, "selector") ?? string.Empty;
        double top = GetDouble(body.RootElement, "top") ?? 0;
        if (string.IsNullOrWhiteSpace(selector)) { await WriteJsonAsync(context.Response, 400, new { ok = false, error = "Specify 'selector'." }, ct); return; }
        string js = $"(() => {{ const el = document.querySelector({JsonSerializer.Serialize(selector)}); if (!el) return null; el.scrollTop = {top.ToString(CultureInfo.InvariantCulture)}; return {{ scrollTop: el.scrollTop, scrollHeight: el.scrollHeight, clientHeight: el.clientHeight }}; }})()";
        string? raw = await EvaluateMainJsAsync(js, ct);
        if (raw is null) { await WriteJsonAsync(context.Response, 404, new { ok = false, error = "Scroll container not found." }, ct); return; }
        using JsonDocument res = JsonDocument.Parse(raw);
        await WriteJsonAsync(context.Response, 200, new
        {
            ok = true,
            scrollTop = res.RootElement.TryGetProperty("scrollTop", out JsonElement st) ? st.GetDouble() : top,
            scrollHeight = res.RootElement.TryGetProperty("scrollHeight", out JsonElement sh) ? sh.GetDouble() : 0,
            clientHeight = res.RootElement.TryGetProperty("clientHeight", out JsonElement ch) ? ch.GetDouble() : 0
        }, ct);
    }

    static async Task HandleCaptureAsync(HttpListenerContext context, CancellationToken ct)
    {
        using JsonDocument body = await ReadJsonBodyAsync(context.Request, ct);
        string? outputPath = GetString(body.RootElement, "outputPath");
        if (string.IsNullOrWhiteSpace(outputPath)) { await WriteJsonAsync(context.Response, 400, new { ok = false, error = "Specify 'outputPath'." }, ct); return; }
        string fullPath = Path.GetFullPath(outputPath);
        if (!await FramelessWindowHost.CaptureMainWindowScreenshotAsync(fullPath).WaitAsync(ct))
        {
            await WriteJsonAsync(context.Response, 503, new { ok = false, error = "Capture preview returned no image data." }, ct);
            return;
        }
        await WriteJsonAsync(context.Response, 200, new { ok = true, path = fullPath, bytes = File.Exists(fullPath) ? new FileInfo(fullPath).Length : 0 }, ct);
    }

    static async Task<ElementRect?> ResolveElementRectAsync(string? selector, string? textContains, CancellationToken ct)
    {
        string sel = string.IsNullOrWhiteSpace(selector) ? "*" : selector;
        string js = $$"""
            (() => {
                const needle = {{JsonSerializer.Serialize(textContains ?? string.Empty)}}.toLowerCase();
                let best = null, bestArea = Infinity;
                for (const el of document.querySelectorAll({{JsonSerializer.Serialize(sel)}})) {
                    const st = getComputedStyle(el);
                    if (st.display === 'none' || st.visibility === 'hidden') continue;
                    const r = el.getBoundingClientRect();
                    if (r.width <= 0 || r.height <= 0) continue;
                    const label = (el.innerText || el.textContent || el.getAttribute('aria-label') || el.getAttribute('title') || '').trim();
                    if (needle && !label.toLowerCase().includes(needle)) continue;
                    const area = r.width * r.height;
                    if (area < bestArea) { bestArea = area; best = { x: r.left + r.width / 2, y: r.top + r.height / 2, width: r.width, height: r.height, text: label.slice(0, 120) }; }
                }
                return best;
            })()
            """;
        string? raw = await EvaluateMainJsAsync(js, ct);
        if (raw is null) return null;
        using JsonDocument doc = JsonDocument.Parse(raw);
        JsonElement r = doc.RootElement;
        return new ElementRect(r.GetProperty("x").GetDouble(), r.GetProperty("y").GetDouble(), r.GetProperty("width").GetDouble(), r.GetProperty("height").GetDouble(), r.TryGetProperty("text", out JsonElement t) ? (t.GetString() ?? string.Empty) : string.Empty);
    }

    static async Task DispatchSingleKeyAsync(string key, string? explicitCode, string? explicitText, CancellationToken ct)
    {
        (int vk, string defaultCode, string? defaultChar) = MapKey(key);
        string code = string.IsNullOrEmpty(explicitCode) ? defaultCode : explicitCode;
        string? charText = !string.IsNullOrEmpty(explicitText) ? explicitText : defaultChar;
        _ = await CallMainCdpAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "rawKeyDown", key, code, windowsVirtualKeyCode = vk, nativeVirtualKeyCode = vk }), ct);
        if (!string.IsNullOrEmpty(charText))
            _ = await CallMainCdpAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "char", key, code, text = charText, unmodifiedText = charText }), ct);
        _ = await CallMainCdpAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = "keyUp", key, code, windowsVirtualKeyCode = vk, nativeVirtualKeyCode = vk }), ct);
    }

    static (int Vk, string Code, string? CharText) MapKey(string key) => key switch
    {
        "Enter" => (13, "Enter", "\r"), "Escape" => (27, "Escape", null),
        "Tab" => (9, "Tab", "\t"), "Backspace" => (8, "Backspace", null),
        "ArrowLeft" => (37, "ArrowLeft", null), "ArrowUp" => (38, "ArrowUp", null),
        "ArrowRight" => (39, "ArrowRight", null), "ArrowDown" => (40, "ArrowDown", null),
        " " or "Space" => (32, "Space", " "), "/" => (191, "Slash", "/"),
        _ when key.Length == 1 => (char.ToUpperInvariant(key[0]), char.IsLetter(key[0]) ? $"Key{char.ToUpperInvariant(key[0])}" : (char.IsDigit(key[0]) ? $"Digit{key[0]}" : string.Empty), key),
        _ => (0, key, null)
    };

    static async Task<string?> EvaluateMainJsAsync(string expression, CancellationToken ct)
    {
        JsonElement? val = await EvaluateMainJsValueAsync(expression, false, ct);
        if (val is null) return null;
        return val.Value.ValueKind switch { JsonValueKind.String => val.Value.GetString(), JsonValueKind.Null or JsonValueKind.Undefined => null, _ => val.Value.GetRawText() };
    }

    static async Task<JsonElement?> EvaluateMainJsValueAsync(string expression, bool awaitPromise, CancellationToken ct)
    {
        string responseJson = await CallMainCdpAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression, awaitPromise, returnByValue = true, userGesture = true }), ct);
        AiStudioCdpUploader.ThrowIfCdpError(responseJson, "Runtime.evaluate");
        using JsonDocument doc = JsonDocument.Parse(responseJson);
        if (AiStudioCdpUploader.TryGetCdpExceptionDetails(doc.RootElement, out string? exText))
            throw new InvalidOperationException($"CDP Runtime.evaluate exception: {exText}");
        if (!doc.RootElement.TryGetProperty("result", out JsonElement res) || !res.TryGetProperty("value", out JsonElement val)) return null;
        return val.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : val.Clone();
    }

    static async Task<string> CallMainCdpAsync(string methodName, string parametersJson, CancellationToken ct)
    {
        if (!FramelessWindowHost.MainWebViewReady || FramelessWindowHost.MainDispatcherQueue is null)
            throw new InvalidOperationException("Main Blazor CoreWebView2 is not ready.");
        using CancellationTokenSource callCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        callCts.CancelAfter(TimeSpan.FromSeconds(RequestTimeoutSeconds));
        return await AiStudioSessionWindow.RunOnDispatcherAsync(FramelessWindowHost.MainDispatcherQueue, async () =>
        {
            CoreWebView2 core = FramelessWindowHost.MainWebView?.CoreWebView2
                ?? throw new InvalidOperationException("Main Blazor CoreWebView2 instance is unavailable.");
            return await core.CallDevToolsProtocolMethodAsync(methodName, parametersJson).AsTask().WaitAsync(callCts.Token);
        }, callCts.Token).WaitAsync(callCts.Token);
    }

    static async Task<JsonDocument> ReadJsonBodyAsync(HttpListenerRequest request, CancellationToken ct)
    {
        if (!request.HasEntityBody) return JsonDocument.Parse("{}");
        using MemoryStream buffer = new();
        await request.InputStream.CopyToAsync(buffer, ct).WaitAsync(ct);
        if (buffer.Length == 0) return JsonDocument.Parse("{}");
        if (buffer.Length > MaxRequestBodyBytes) throw new InvalidOperationException("Request payload exceeds size limit.");
        return JsonDocument.Parse(buffer.ToArray());
    }

    static string? GetString(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    static bool GetBool(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.True;

    static double? GetDouble(JsonElement root, string name) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(name, out JsonElement p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out double v) ? v : null;

    static async Task WriteJsonAsync(HttpListenerResponse response, int statusCode, object payload, CancellationToken ct)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        response.StatusCode = statusCode;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes, ct).AsTask().WaitAsync(ct);
    }

    static async Task TryWriteJsonAsync(HttpListenerResponse response, int statusCode, object payload, CancellationToken ct)
    {
        try { await WriteJsonAsync(response, statusCode, payload, ct); }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            Log($"[DebugApiServer] Failed writing error response ({statusCode}): {ex.Message}", LogLevel.Debug, isRun: IsLogEnabled);
        }
    }

    sealed record ElementRect(double X, double Y, double Width, double Height, string Text);
}
#endif
