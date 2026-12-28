using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace MyCoolHarness.MainProject.UI.Elements.Core;

/// <summary>A viewport-relative geometry snapshot; browser layout cost is separate from reference lookup.</summary>
/// <param name="X">Left edge coordinate relative to the viewport.</param>
/// <param name="Y">Top edge coordinate relative to the viewport.</param>
/// <param name="Width">Element width in CSS pixels.</param>
/// <param name="Height">Element height in CSS pixels.</param>
/// <param name="ViewportWidth">Current viewport width in CSS pixels.</param>
/// <param name="ViewportHeight">Current viewport height in CSS pixels.</param>
public sealed record ElementBounds(double X, double Y, double Width, double Height, double ViewportWidth, double ViewportHeight)
{
    /// <summary>Gets the right edge coordinate relative to the viewport.</summary>
    public double Right => X + Width;

    /// <summary>Gets the bottom edge coordinate relative to the viewport.</summary>
    public double Bottom => Y + Height;

    /// <summary>Determines whether the specified viewport coordinate lies within this rectangle.</summary>
    /// <param name="x">Horizontal viewport coordinate.</param>
    /// <param name="y">Vertical viewport coordinate.</param>
    /// <returns>True when the coordinate falls inside the bounds; otherwise false.</returns>
    public bool Contains(double x, double y) => x >= X && x <= Right && y >= Y && y <= Bottom;
}

/// <summary>Selects the CSS positioning strategy applied by <see cref="ElementHandle.SetPositionAsync"/>.</summary>
public enum ElementPositionMode
{
    /// <summary>Positions the element relative to its nearest positioned ancestor.</summary>
    Absolute,

    /// <summary>Positions the element relative to the browser viewport.</summary>
    Fixed
}

/// <summary>A viewport-relative point, usable by cursor tooltips and context menus.</summary>
/// <param name="X">Horizontal coordinate in CSS pixels.</param>
/// <param name="Y">Vertical coordinate in CSS pixels.</param>
public sealed record PopupPoint(double X, double Y);

/// <summary>Retains a direct browser-object handle after binding, without repeated selector searches in application code.</summary>
/// <param name="javascript">Blazor JS interop runtime.</param>
/// <param name="currentElement">Accessor returning the current native <see cref="ElementReference"/>.</param>
public sealed class ElementHandle(IJSRuntime javascript, Func<ElementReference> currentElement) : IAsyncDisposable
{
    const bool IsLogEnabled = true;
    readonly SemaphoreSlim Gate = new(1, 1);
    IJSObjectReference? Module, Handle;
    ElementReference Bound;
    bool Disposed;

    /// <summary>Reads the current viewport-relative bounding rectangle of the bound DOM element.</summary>
    /// <param name="token">Cancellation token for the JS interop call.</param>
    /// <returns>Viewport-relative bounds snapshot.</returns>
    public async ValueTask<ElementBounds> GetBoundsAsync(CancellationToken token = default)
    {
        await Gate.WaitAsync(token);
        try
        {
            IJSObjectReference bound = await BindAsync(token);
            ElementBounds bounds = await bound.InvokeAsync<ElementBounds>("bounds", token);
            Log($"Native bounds read; bounds={bounds}", Run: IsLogEnabled);
            return bounds;
        }
        catch (JSException error)
        {
            Log($"Reading element bounds failed: {error.Message}", Run: IsLogEnabled);
            throw;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Updates the element's CSS coordinates in the browser DOM.</summary>
    /// <param name="x">Target horizontal coordinate in CSS pixels.</param>
    /// <param name="y">Target vertical coordinate in CSS pixels.</param>
    /// <param name="mode">CSS positioning mode.</param>
    /// <param name="token">Cancellation token for the JS interop call.</param>
    public async ValueTask SetPositionAsync(double x, double y, ElementPositionMode mode = ElementPositionMode.Fixed, CancellationToken token = default)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y))
        {
            throw new ArgumentOutOfRangeException(nameof(x));
        }

        await Gate.WaitAsync(token);
        try
        {
            IJSObjectReference bound = await BindAsync(token);
            await bound.InvokeVoidAsync("position", token, x, y, mode == ElementPositionMode.Fixed ? "fixed" : "absolute");
        }
        catch (JSException error)
        {
            Log($"Setting element position failed: {error.Message}", Run: IsLogEnabled);
            throw;
        }
        finally
        {
            Gate.Release();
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
            Module ??= await javascript.InvokeAsync<IJSObjectReference>("import", token, "./_content/MainProject/ui/element.js");
            Handle = await Module.InvokeAsync<IJSObjectReference>("bind", token, element);
            Bound = element;
            Log("Native element reference bound", Run: IsLogEnabled);
            return Handle;
        }
        catch (JSException error)
        {
            Log($"Binding element handle failed: {error.Message}", Run: IsLogEnabled);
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
            try
            {
                if (Handle is not null)
                {
                    await Handle.DisposeAsync();
                }
            }
            catch (JSDisconnectedException)
            {
                // Host already disconnected during teardown.
            }
            finally
            {
                if (Module is not null)
                {
                    try
                    {
                        await Module.DisposeAsync();
                    }
                    catch (JSDisconnectedException)
                    {
                        // Host already disconnected during teardown.
                    }
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }
}
