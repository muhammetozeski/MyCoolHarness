using MyCoolHarness.MainProject.Constants.ThemeConstants;

namespace MyCoolHarness.MainProject.UI.Elements.Core;

/// <summary>Viewport-relative rectangle coordinates for floating windows and modals.</summary>
/// <param name="X">Left edge in CSS pixels.</param>
/// <param name="Y">Top edge in CSS pixels.</param>
/// <param name="Width">Window width in CSS pixels.</param>
/// <param name="Height">Window height in CSS pixels.</param>
public readonly record struct WindowRect(double X, double Y, double Width, double Height);

/// <summary>Identifies which edge or corner handle is actively resizing a <see cref="DesktopWindow"/>.</summary>
public enum WindowResizeEdge
{
    /// <summary>No resize gesture is active.</summary>
    None,
    /// <summary>North (top) edge.</summary>
    N,
    /// <summary>South (bottom) edge.</summary>
    S,
    /// <summary>East (right) edge.</summary>
    E,
    /// <summary>West (left) edge.</summary>
    W,
    /// <summary>North-east (top-right) corner.</summary>
    NE,
    /// <summary>North-west (top-left) corner.</summary>
    NW,
    /// <summary>South-east (bottom-right) corner.</summary>
    SE,
    /// <summary>South-west (bottom-left) corner.</summary>
    SW
}

/// <summary>
/// Manages two isolated C# z-index bands (base windows up to 899, modals from 1000 to 1499) and pure geometry clamping.
/// </summary>
public static class WindowLayerManager
{
    const int BaseStartZ = 10;
    const int BaseMaxZ = AppMeasures.ZLayer.BaseWindowMax;
    const int ModalStartZ = AppMeasures.ZLayer.ModalBase;
    const int ModalMaxZ = AppMeasures.ZLayer.ModalPopover - 1;

    static readonly Lock LayerSync = new();
    static readonly Dictionary<string, WindowLayerEntry> Windows = new(StringComparer.Ordinal);
    static int _currentBaseZ = BaseStartZ;
    static int _currentModalZ = ModalStartZ;
    static long _nextSequence;

    /// <summary>Raised outside the layer lock whenever registered window z-indices in a band are renumbered to reclaim ceiling slots.</summary>
    public static event Action? LayersCompacted;

    /// <summary>Gets the current highest z-index assigned in the requested layer band.</summary>
    /// <param name="isModal">True for the modal band (1000..1499); false for the base band (10..899).</param>
    /// <returns>Current top z-index value for that layer.</returns>
    public static int GetTopZIndex(bool isModal)
    {
        lock (LayerSync)
        {
            return isModal ? _currentModalZ : _currentBaseZ;
        }
    }

    /// <summary>Registers a window in the base or modal band so ceiling compaction preserves its stacking order.</summary>
    /// <param name="windowId">Stable identifier for the window instance.</param>
    /// <param name="isModal">True for the modal band (1000..1499); false for the base band (10..899).</param>
    /// <returns>Assigned z-index for the window.</returns>
    public static int RegisterWindow(string windowId, bool isModal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowId);
        bool compacted = false;
        int assignedZ;

        lock (LayerSync)
        {
            if (Windows.TryGetValue(windowId, out WindowLayerEntry? existing) && existing.IsModal == isModal)
            {
                return existing.ZIndex;
            }

            assignedZ = AllocateTopZLocked(windowId, isModal, out compacted);
            Windows[windowId] = new WindowLayerEntry(windowId, isModal, assignedZ, ++_nextSequence);
        }

        if (compacted)
        {
            LayersCompacted?.Invoke();
        }

        return assignedZ;
    }

    /// <summary>Removes a closed or disposed window from layer compaction tracking.</summary>
    /// <param name="windowId">Stable identifier for the window instance.</param>
    public static void UnregisterWindow(string windowId)
    {
        if (string.IsNullOrWhiteSpace(windowId))
        {
            return;
        }

        lock (LayerSync)
        {
            Windows.Remove(windowId);
        }
    }

    /// <summary>Returns the current z-index recorded for a registered window.</summary>
    /// <param name="windowId">Stable identifier for the window instance.</param>
    /// <returns>Current z-index, or 0 when the window is not registered.</returns>
    public static int GetZIndex(string windowId)
    {
        if (string.IsNullOrWhiteSpace(windowId))
        {
            return 0;
        }

        lock (LayerSync)
        {
            return Windows.TryGetValue(windowId, out WindowLayerEntry? entry) ? entry.ZIndex : 0;
        }
    }

    /// <summary>Raises a specific registered window (registering it if absent) to the top of its band, compacting on ceiling.</summary>
    /// <param name="windowId">Stable identifier for the window instance.</param>
    /// <param name="isModal">True for the modal band; false for the base window band.</param>
    /// <returns>Highest z-index assigned to <paramref name="windowId"/> within its layer range.</returns>
    public static int BringToFront(string windowId, bool isModal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowId);
        bool compacted;
        int assignedZ;

        lock (LayerSync)
        {
            assignedZ = AllocateTopZLocked(windowId, isModal, out compacted);
            if (Windows.TryGetValue(windowId, out WindowLayerEntry? existing))
            {
                existing.IsModal = isModal;
                existing.ZIndex = assignedZ;
                existing.Sequence = ++_nextSequence;
            }
            else
            {
                Windows[windowId] = new WindowLayerEntry(windowId, isModal, assignedZ, ++_nextSequence);
            }
        }

        if (compacted)
        {
            LayersCompacted?.Invoke();
        }

        return assignedZ;
    }

    /// <summary>Allocates and returns a raised z-index within the isolated base or modal band, compacting registered entries on ceiling.</summary>
    /// <param name="isModal">True to allocate inside the modal band; false for the base window band.</param>
    /// <returns>Assigned z-index strictly bounded to its layer range.</returns>
    public static int BringToFront(bool isModal)
    {
        bool compacted;
        int assignedZ;

        lock (LayerSync)
        {
            assignedZ = AllocateTopZLocked(null, isModal, out compacted);
        }

        if (compacted)
        {
            LayersCompacted?.Invoke();
        }

        return assignedZ;
    }

    /// <summary>Clamps a window rectangle so its dimensions and position stay finite and visible inside the viewport.</summary>
    /// <param name="rect">Candidate window rectangle.</param>
    /// <param name="viewportWidth">Available viewport width in CSS pixels.</param>
    /// <param name="viewportHeight">Available viewport height in CSS pixels.</param>
    /// <param name="minWidth">Minimum permitted window width.</param>
    /// <param name="minHeight">Minimum permitted window height.</param>
    /// <returns>Clamped rectangle within the viewport boundaries.</returns>
    public static WindowRect ClampRect(
        WindowRect rect,
        double viewportWidth,
        double viewportHeight,
        double minWidth = AppMeasures.Size.MinWindowWidth,
        double minHeight = AppMeasures.Size.MinWindowHeight)
    {
        bool hasViewportW = double.IsFinite(viewportWidth) && viewportWidth > 0;
        bool hasViewportH = double.IsFinite(viewportHeight) && viewportHeight > 0;
        double safeMinW = SanitizeNonNegative(minWidth);
        double safeMinH = SanitizeNonNegative(minHeight);
        double effectiveMinW = hasViewportW ? Math.Min(safeMinW, viewportWidth) : safeMinW;
        double effectiveMinH = hasViewportH ? Math.Min(safeMinH, viewportHeight) : safeMinH;

        double safeRectW = SanitizeNonNegative(rect.Width, effectiveMinW);
        double safeRectH = SanitizeNonNegative(rect.Height, effectiveMinH);
        double safeRectX = SanitizeFinite(rect.X);
        double safeRectY = SanitizeFinite(rect.Y);

        double width = hasViewportW
            ? Math.Clamp(safeRectW, effectiveMinW, viewportWidth)
            : Math.Max(effectiveMinW, safeRectW);
        double height = hasViewportH
            ? Math.Clamp(safeRectH, effectiveMinH, viewportHeight)
            : Math.Max(effectiveMinH, safeRectH);

        double maxX = hasViewportW ? Math.Max(0, viewportWidth - width) : Math.Max(0, safeRectX);
        double maxY = hasViewportH ? Math.Max(0, viewportHeight - height) : Math.Max(0, safeRectY);
        double x = Math.Clamp(safeRectX, 0, maxX);
        double y = Math.Clamp(safeRectY, 0, maxY);
        return new WindowRect(x, y, width, height);
    }

    /// <summary>Computes a centered window rectangle clamped inside the provided viewport size.</summary>
    /// <param name="width">Desired window width in CSS pixels.</param>
    /// <param name="height">Desired window height in CSS pixels.</param>
    /// <param name="viewportWidth">Viewport width in CSS pixels.</param>
    /// <param name="viewportHeight">Viewport height in CSS pixels.</param>
    /// <param name="minWidth">Minimum window width.</param>
    /// <param name="minHeight">Minimum window height.</param>
    /// <returns>Centered and clamped rectangle.</returns>
    public static WindowRect CenterRect(
        double width,
        double height,
        double viewportWidth,
        double viewportHeight,
        double minWidth = AppMeasures.Size.MinWindowWidth,
        double minHeight = AppMeasures.Size.MinWindowHeight)
    {
        bool hasViewportW = double.IsFinite(viewportWidth) && viewportWidth > 0;
        bool hasViewportH = double.IsFinite(viewportHeight) && viewportHeight > 0;
        WindowRect sized = ClampRect(new WindowRect(0, 0, width, height), viewportWidth, viewportHeight, minWidth, minHeight);
        double x = hasViewportW ? (viewportWidth - sized.Width) / 2.0 : 0;
        double y = hasViewportH ? (viewportHeight - sized.Height) / 2.0 : 0;
        return ClampRect(sized with { X = x, Y = y }, viewportWidth, viewportHeight, minWidth, minHeight);
    }

    /// <summary>Applies a pointer delta to the starting rectangle for the specified resize edge or corner.</summary>
    /// <param name="start">Rectangle captured when resizing started.</param>
    /// <param name="edge">Active edge or corner handle.</param>
    /// <param name="deltaX">Horizontal pointer displacement in CSS pixels.</param>
    /// <param name="deltaY">Vertical pointer displacement in CSS pixels.</param>
    /// <param name="viewportWidth">Viewport width in CSS pixels.</param>
    /// <param name="viewportHeight">Viewport height in CSS pixels.</param>
    /// <param name="minWidth">Minimum window width.</param>
    /// <param name="minHeight">Minimum window height.</param>
    /// <returns>Updated and clamped rectangle.</returns>
    public static WindowRect ResizeRect(
        WindowRect start,
        WindowResizeEdge edge,
        double deltaX,
        double deltaY,
        double viewportWidth,
        double viewportHeight,
        double minWidth = AppMeasures.Size.MinWindowWidth,
        double minHeight = AppMeasures.Size.MinWindowHeight)
    {
        bool hasViewportW = double.IsFinite(viewportWidth) && viewportWidth > 0;
        bool hasViewportH = double.IsFinite(viewportHeight) && viewportHeight > 0;
        double safeMinW = SanitizeNonNegative(minWidth);
        double safeMinH = SanitizeNonNegative(minHeight);
        double effectiveMinW = hasViewportW ? Math.Min(safeMinW, viewportWidth) : safeMinW;
        double effectiveMinH = hasViewportH ? Math.Min(safeMinH, viewportHeight) : safeMinH;

        WindowRect safeStart = ClampRect(start, viewportWidth, viewportHeight, effectiveMinW, effectiveMinH);
        double safeDeltaX = SanitizeFinite(deltaX);
        double safeDeltaY = SanitizeFinite(deltaY);

        double x = safeStart.X;
        double y = safeStart.Y;
        double width = safeStart.Width;
        double height = safeStart.Height;
        double right = safeStart.X + safeStart.Width;
        double bottom = safeStart.Y + safeStart.Height;

        if (edge is WindowResizeEdge.E or WindowResizeEdge.NE or WindowResizeEdge.SE)
        {
            double maxRight = hasViewportW ? viewportWidth : SanitizeFinite(right + Math.Max(0, safeDeltaX), right);
            width = Math.Clamp(safeStart.Width + safeDeltaX, effectiveMinW, Math.Max(effectiveMinW, maxRight - safeStart.X));
        }

        if (edge is WindowResizeEdge.S or WindowResizeEdge.SE or WindowResizeEdge.SW)
        {
            double maxBottom = hasViewportH ? viewportHeight : SanitizeFinite(bottom + Math.Max(0, safeDeltaY), bottom);
            height = Math.Clamp(safeStart.Height + safeDeltaY, effectiveMinH, Math.Max(effectiveMinH, maxBottom - safeStart.Y));
        }

        if (edge is WindowResizeEdge.W or WindowResizeEdge.NW or WindowResizeEdge.SW)
        {
            double targetWidth = Math.Clamp(safeStart.Width - safeDeltaX, effectiveMinW, Math.Max(effectiveMinW, right));
            x = Math.Max(0, right - targetWidth);
            width = right - x;
        }

        if (edge is WindowResizeEdge.N or WindowResizeEdge.NE or WindowResizeEdge.NW)
        {
            double targetHeight = Math.Clamp(safeStart.Height - safeDeltaY, effectiveMinH, Math.Max(effectiveMinH, bottom));
            y = Math.Max(0, bottom - targetHeight);
            height = bottom - y;
        }

        return ClampRect(new WindowRect(x, y, width, height), viewportWidth, viewportHeight, effectiveMinW, effectiveMinH);
    }

    static int AllocateTopZLocked(string? promotedWindowId, bool isModal, out bool compacted)
    {
        int startZ = isModal ? ModalStartZ : BaseStartZ;
        int maxZ = isModal ? ModalMaxZ : BaseMaxZ;
        int currentZ = isModal ? _currentModalZ : _currentBaseZ;

        if (currentZ < maxZ)
        {
            compacted = false;
            int nextZ = currentZ + 1;
            SetCurrentZLocked(isModal, nextZ);
            return nextZ;
        }

        compacted = true;
        int compactedTopZ = CompactBandLocked(promotedWindowId, isModal, startZ, maxZ);
        SetCurrentZLocked(isModal, compactedTopZ);
        return compactedTopZ;
    }

    static int CompactBandLocked(string? promotedWindowId, bool isModal, int startZ, int maxZ)
    {
        List<WindowLayerEntry> others = [.. Windows.Values
            .Where(entry => entry.IsModal == isModal &&
                (promotedWindowId is null || !string.Equals(entry.WindowId, promotedWindowId, StringComparison.Ordinal)))
            .OrderBy(static entry => entry.ZIndex)
            .ThenBy(static entry => entry.Sequence)];

        int availableForOthers = Math.Max(0, maxZ - startZ);
        if (others.Count <= availableForOthers)
        {
            for (int i = 0; i < others.Count; i++)
            {
                others[i].ZIndex = startZ + i;
            }

            return Math.Min(startZ + others.Count, maxZ);
        }

        int spread = Math.Max(1, availableForOthers);
        for (int i = 0; i < others.Count; i++)
        {
            others[i].ZIndex = Math.Min(maxZ - 1, startZ + (int)((long)i * spread / others.Count));
        }

        return maxZ;
    }

    static void SetCurrentZLocked(bool isModal, int value)
    {
        if (isModal)
        {
            _currentModalZ = value;
        }
        else
        {
            _currentBaseZ = value;
        }
    }

    static double SanitizeNonNegative(double value, double fallback = 0) =>
        double.IsFinite(value) && value >= 0 ? value : fallback;

    static double SanitizeFinite(double value, double fallback = 0) =>
        double.IsFinite(value) ? value : fallback;

    sealed class WindowLayerEntry(string windowId, bool isModal, int zIndex, long sequence)
    {
        public string WindowId { get; } = windowId;
        public bool IsModal { get; set; } = isModal;
        public int ZIndex { get; set; } = zIndex;
        public long Sequence { get; set; } = sequence;
    }
}
