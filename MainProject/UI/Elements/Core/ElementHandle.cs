using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace MyCoolHarness.MainProject.UI.Elements.Core;

/// <summary>Viewport-relative bounding rectangle snapshot returned by <see cref="ElementHandle.GetBoundsAsync"/>.</summary>
/// <param name="X">Left edge coordinate in CSS pixels.</param>
/// <param name="Y">Top edge coordinate in CSS pixels.</param>
/// <param name="Width">Element width in CSS pixels.</param>
/// <param name="Height">Element height in CSS pixels.</param>
/// <param name="ViewportWidth">Browser viewport width in CSS pixels.</param>
/// <param name="ViewportHeight">Browser viewport height in CSS pixels.</param>
public sealed record ElementBounds(double X, double Y, double Width, double Height, double ViewportWidth, double ViewportHeight)
{
    /// <summary>Gets the right edge coordinate in CSS pixels.</summary>
    public double Right => X + Width;

    /// <summary>Gets the bottom edge coordinate in CSS pixels.</summary>
    public double Bottom => Y + Height;

    /// <summary>Checks whether the specified viewport coordinate lies inside this rectangle.</summary>
    /// <param name="x">Horizontal viewport coordinate.</param>
    /// <param name="y">Vertical viewport coordinate.</param>
    /// <returns>True when the point lies inside or on the border.</returns>
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

/// <summary>CSS positioning strategy applied by <see cref="ElementHandle.SetPositionAsync"/>.</summary>
public enum ElementPositionMode
{
    /// <summary>Positions relative to the nearest positioned ancestor.</summary>
    Absolute,
    /// <summary>Positions relative to the browser viewport.</summary>
    Fixed
}

/// <summary>Viewport-relative coordinate used by anchored popups and tooltips.</summary>
/// <param name="X">Horizontal coordinate in CSS pixels.</param>
/// <param name="Y">Vertical coordinate in CSS pixels.</param>
public sealed record PopupPoint(double X, double Y);

/// <summary>Scroll container metrics snapshot returned by <see cref="ElementHandle.GetScrollStateAsync"/>.</summary>
/// <param name="ScrollTop">Current vertical scroll offset in CSS pixels.</param>
/// <param name="ScrollHeight">Total scrollable content height in CSS pixels.</param>
/// <param name="ClientHeight">Visible container height in CSS pixels.</param>
/// <param name="DistanceFromBottom">Remaining vertical distance to the bottom edge in CSS pixels.</param>
/// <param name="IsNearBottom">True when <paramref name="DistanceFromBottom"/> is within the near-bottom threshold.</param>
public sealed record ScrollState(double ScrollTop, double ScrollHeight, double ClientHeight, double DistanceFromBottom, bool IsNearBottom);

/// <summary>File payload delivered from browser drag-and-drop through <see cref="ElementHandle.AttachFileDropAsync"/>.</summary>
/// <param name="Name">Original file name.</param>
/// <param name="MimeType">Browser-reported MIME type, or empty string if unknown.</param>
/// <param name="Base64">Base64-encoded file bytes without the data URL prefix.</param>
/// <param name="SizeBytes">File length in bytes.</param>
public sealed record DroppedFilePayload(string Name, string MimeType, string Base64, long SizeBytes);

/// <summary>Retains a direct JS object handle for one native DOM element and centralizes all <c>IJSRuntime</c> calls.</summary>
/// <param name="javascript">Blazor JS interop runtime.</param>
/// <param name="currentElement">Accessor returning the current native <see cref="ElementReference"/>.</param>
public sealed class ElementHandle(IJSRuntime javascript, Func<ElementReference> currentElement) : IAsyncDisposable
{
    const bool IsLogEnabled = true;
    const string ModulePath = "./_content/MainProject/ui/element.js";

    readonly SemaphoreSlim Gate = new(1, 1);
    IJSObjectReference? Module, Handle;
    ElementReference Bound;
    bool Disposed;

    /// <summary>Reads the current viewport-relative bounding rectangle of the element.</summary>
    /// <param name="token">Cancellation token for the JS call.</param>
    /// <returns>Viewport-relative bounds snapshot.</returns>
    public ValueTask<ElementBounds> GetBoundsAsync(CancellationToken token = default) =>
        InvokeBoundAsync<ElementBounds>("bounds", token);

    /// <summary>Updates the element's inline CSS position coordinates.</summary>
    /// <param name="x">Horizontal offset in CSS pixels.</param>
    /// <param name="y">Vertical offset in CSS pixels.</param>
    /// <param name="mode">CSS positioning mode.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    public ValueTask SetPositionAsync(double x, double y, ElementPositionMode mode = ElementPositionMode.Fixed, CancellationToken token = default)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        return InvokeVoidBoundAsync("position", token, x, y, mode == ElementPositionMode.Fixed ? "fixed" : "absolute");
    }

    /// <summary>Moves keyboard focus onto the element.</summary>
    /// <param name="preventScroll">When true, suppresses scrolling the element into view.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    public ValueTask FocusAsync(bool preventScroll = true, CancellationToken token = default) =>
        InvokeVoidBoundAsync("focus", token, preventScroll);

    /// <summary>Captures pointer events on the element for smooth dragging and resizing.</summary>
    /// <param name="pointerId">Active browser pointer identifier.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    public ValueTask SetPointerCaptureAsync(long pointerId, CancellationToken token = default) =>
        InvokeVoidBoundAsync("setPointerCapture", token, pointerId);

    /// <summary>Releases a previously captured pointer from the element.</summary>
    /// <param name="pointerId">Captured browser pointer identifier.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    public ValueTask ReleasePointerCaptureAsync(long pointerId, CancellationToken token = default) =>
        InvokeVoidBoundAsync("releasePointerCapture", token, pointerId);

    /// <summary>Reads current vertical scroll offsets and near-bottom status from the element.</summary>
    /// <param name="token">Cancellation token for the JS call.</param>
    /// <returns>Current scroll metrics snapshot.</returns>
    public ValueTask<ScrollState> GetScrollStateAsync(CancellationToken token = default) =>
        InvokeBoundAsync<ScrollState>("scrollState", token);

    /// <summary>Scrolls the container element to its bottom edge.</summary>
    /// <param name="smooth">When true, uses smooth browser scrolling.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    public ValueTask ScrollToBottomAsync(bool smooth = false, CancellationToken token = default) =>
        InvokeVoidBoundAsync("scrollToBottom", token, smooth);

    /// <summary>Resizes a textarea element to fit its content up to <paramref name="maxHeightPx"/>.</summary>
    /// <param name="maxHeightPx">Maximum allowed height in CSS pixels; zero or less disables capping.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    /// <returns>The applied height in CSS pixels.</returns>
    public ValueTask<double> SyncTextareaHeightAsync(int maxHeightPx, CancellationToken token = default) =>
        InvokeBoundAsync<double>("syncTextareaHeight", token, maxHeightPx);

    /// <summary>Suppresses the browser default action for specific key names on this element without blocking normal typing.</summary>
    /// <param name="keys">KeyboardEvent.key values whose default action should be prevented.</param>
    /// <param name="allowShiftBypass">When true, pressing Shift together with a key permits its default action.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    /// <returns>Disposable handle that detaches the keydown listener.</returns>
    public async ValueTask<IAsyncDisposable> AttachPreventDefaultKeysAsync(IReadOnlyList<string> keys, bool allowShiftBypass = true, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(keys);
        await Gate.WaitAsync(token);
        try
        {
            IJSObjectReference bound = await BindAsync(token);
            IJSObjectReference subscription = await bound.InvokeAsync<IJSObjectReference>("preventDefaultKeys", token, keys.ToArray(), allowShiftBypass);
            return new JsSubscription(subscription, null);
        }
        catch (JSException error)
        {
            Log($"ElementHandle.preventDefaultKeys failed: {error.Message}", isRun: IsLogEnabled);
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Attaches high-frequency local pointer drag and 8-direction resize handling inside JS, notifying C# once on gesture completion.</summary>
    /// <param name="onGestureCompleted">Callback invoked once with the final clamped <c>(x, y, width, height)</c> rectangle.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    /// <returns>Disposable handle that detaches the gesture listeners.</returns>
    public async ValueTask<IAsyncDisposable> AttachWindowGesturesAsync(
        Func<double, double, double, double, Task> onGestureCompleted,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(onGestureCompleted);
        DotNetObjectReference<WindowGestureReceiver> receiverRef = DotNetObjectReference.Create(new WindowGestureReceiver(onGestureCompleted));
        await Gate.WaitAsync(token);
        try
        {
            IJSObjectReference bound = await BindAsync(token);
            IJSObjectReference subscription = await bound.InvokeAsync<IJSObjectReference>("attachWindowGestures", token, receiverRef);
            return new JsSubscription(subscription, receiverRef);
        }
        catch
        {
            receiverRef.Dispose();
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Subscribes to drag-and-drop file events on the element and forwards base64 payloads to C#.</summary>
    /// <param name="onFilesDropped">Callback invoked with decoded file payloads.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    /// <returns>Disposable handle that detaches the browser listeners.</returns>
    public async ValueTask<IAsyncDisposable> AttachFileDropAsync(Func<DroppedFilePayload[], Task> onFilesDropped, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(onFilesDropped);
        DotNetObjectReference<FileDropReceiver> receiverRef = DotNetObjectReference.Create(new FileDropReceiver(onFilesDropped));
        await Gate.WaitAsync(token);
        try
        {
            IJSObjectReference bound = await BindAsync(token);
            IJSObjectReference subscription = await bound.InvokeAsync<IJSObjectReference>("attachFileDrop", token, receiverRef);
            return new JsSubscription(subscription, receiverRef);
        }
        catch
        {
            receiverRef.Dispose();
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>
    /// Listens in the capture phase for pointer-down events outside this surface and optional <paramref name="anchor"/>
    /// without swallowing clicks.
    /// </summary>
    /// <param name="anchor">Optional trigger element whose clicks do not dismiss the surface.</param>
    /// <param name="onOutsidePointerDown">Callback invoked on outside pointer-down events.</param>
    /// <param name="token">Cancellation token for the JS call.</param>
    /// <returns>Disposable handle that removes the document listener.</returns>
    public async ValueTask<IAsyncDisposable> ObserveOutsidePointerDownAsync(ElementHandle? anchor, Func<Task> onOutsidePointerDown, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(onOutsidePointerDown);
        DotNetObjectReference<OutsidePointerReceiver> receiverRef = DotNetObjectReference.Create(new OutsidePointerReceiver(onOutsidePointerDown));
        await Gate.WaitAsync(token);
        try
        {
            IJSObjectReference module = await EnsureModuleAsync(token);
            ElementReference surfaceRef = currentElement();
            object? anchorArg = null;
            if (anchor is not null)
            {
                ElementReference anchorRef = anchor.TryGetElementReference();
                if (anchorRef.Context is not null)
                {
                    anchorArg = anchorRef;
                }
            }

            IJSObjectReference subscription = await module.InvokeAsync<IJSObjectReference>("observeOutsidePointerDown", token, surfaceRef, anchorArg, receiverRef);
            return new JsSubscription(subscription, receiverRef);
        }
        catch
        {
            receiverRef.Dispose();
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    ElementReference TryGetElementReference() => currentElement();

    async ValueTask<T> InvokeBoundAsync<T>(string method, CancellationToken token, params object?[] args)
    {
        await Gate.WaitAsync(token);
        try
        {
            IJSObjectReference bound = await BindAsync(token);
            return await bound.InvokeAsync<T>(method, token, args);
        }
        catch (JSException error)
        {
            Log($"ElementHandle.{method} failed: {error.Message}", isRun: IsLogEnabled);
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    async ValueTask InvokeVoidBoundAsync(string method, CancellationToken token, params object?[] args)
    {
        await Gate.WaitAsync(token);
        try
        {
            IJSObjectReference bound = await BindAsync(token);
            await bound.InvokeVoidAsync(method, token, args);
        }
        catch (JSException error)
        {
            Log($"ElementHandle.{method} failed: {error.Message}", isRun: IsLogEnabled);
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    async ValueTask<IJSObjectReference> EnsureModuleAsync(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        if (Module is not null)
        {
            return Module;
        }

        try
        {
            Module = await javascript.InvokeAsync<IJSObjectReference>("import", token, ModulePath);
            return Module;
        }
        catch (JSException error)
        {
            Log($"Loading JS module '{ModulePath}' failed: {error.Message}", isRun: IsLogEnabled);
            throw;
        }
    }

    async ValueTask<IJSObjectReference> BindAsync(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        ElementReference element = currentElement();
        if (Handle is not null && Bound.Equals(element))
        {
            return Handle;
        }

        if (Handle is not null)
        {
            await Handle.DisposeAsync();
            Handle = null;
        }

        try
        {
            IJSObjectReference module = await EnsureModuleAsync(token);
            Handle = await module.InvokeAsync<IJSObjectReference>("bind", token, element);
            Bound = element;
            return Handle;
        }
        catch (JSException error)
        {
            Log($"Binding element handle failed: {error.Message}", isRun: IsLogEnabled);
            throw;
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Gate.WaitAsync();
        try
        {
            if (Disposed)
            {
                return;
            }

            Disposed = true;
            await DisposeJsQuietlyAsync(Handle);
            await DisposeJsQuietlyAsync(Module);
            Handle = null;
            Module = null;
        }
        finally
        {
            Gate.Release();
        }
    }

    static async ValueTask DisposeJsQuietlyAsync(IJSObjectReference? reference)
    {
        if (reference is null)
        {
            return;
        }

        try
        {
            await reference.DisposeAsync();
        }
        catch (JSDisconnectedException)
        {
            // Host already disconnected during teardown.
        }
        catch (JSException)
        {
            // Ignore transient interop teardown failures.
        }
    }

    sealed class FileDropReceiver(Func<DroppedFilePayload[], Task> callback)
    {
        [JSInvokable]
        public Task OnFilesDropped(DroppedFilePayload[] files) => callback(files ?? []);
    }

    sealed class WindowGestureReceiver(Func<double, double, double, double, Task> callback)
    {
        [JSInvokable]
        public Task OnWindowGestureCompleted(double x, double y, double width, double height) => callback(x, y, width, height);
    }

    sealed class OutsidePointerReceiver(Func<Task> callback)
    {
        [JSInvokable]
        public Task OutsidePointerDown() => callback();
    }

    sealed class JsSubscription(IJSObjectReference subscription, IDisposable? dotNetRef) : IAsyncDisposable
    {
        bool Disposed;

        public async ValueTask DisposeAsync()
        {
            if (Disposed)
            {
                return;
            }

            Disposed = true;
            try
            {
                await subscription.InvokeVoidAsync("dispose");
            }
            catch (JSDisconnectedException)
            {
                // Host already disconnected during teardown.
            }
            catch (JSException)
            {
                // Ignore stale DOM listeners during teardown.
            }
            finally
            {
                await DisposeJsQuietlyAsync(subscription);
                dotNetRef?.Dispose();
            }
        }
    }
}
