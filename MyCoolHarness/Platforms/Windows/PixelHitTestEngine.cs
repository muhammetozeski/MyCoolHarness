#if WINDOWS
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.System.WinRT;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;
using WinRT;
using static MyCoolHarness.MainProject.zTests.Logger;

namespace MyCoolHarness.Platforms.Windows;

/// <summary>Captures the host HWND via Windows Graphics Capture and toggles <c>WS_EX_TRANSPARENT</c> from a 1x1 D3D11 alpha readback at 100 Hz.</summary>
internal sealed unsafe class PixelHitTestEngine : IDisposable
{
    const bool IsLogEnabled = true;
    const int StagingSlotCount = 2;
    const uint DefaultSubresource = 0;
    const long CaptureRetryCooldownMs = 3000;

    static readonly Guid CaptureItemIid = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    static readonly Guid Texture2DIid = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    static readonly Guid CaptureSession3Iid = new("F2CDD966-22AE-5EA1-9596-3A289344C3BE");

    readonly HWND WindowHandle;
    readonly int WindowLeft;
    readonly int WindowTop;
    readonly ID3D11Texture2D?[] StagingTextures = new ID3D11Texture2D?[StagingSlotCount];
    readonly nint[] StagingPointers = new nint[StagingSlotCount];
    readonly bool[] SlotPending = new bool[StagingSlotCount];

    ID3D11Device? D3dDevice;
    nint D3dDevicePointer;
    ID3D11DeviceContext? D3dContext;
    nint D3dContextPointer;
    IDirect3DDevice? WinrtDevice;
    GraphicsCaptureItem? CaptureItem;
    Direct3D11CaptureFramePool? FramePool;
    GraphicsCaptureSession? CaptureSession;
    nint GpuCachePointer;

    int WriteSlot, TextureWidth, TextureHeight, LastCursorX, LastCursorY;
    long NextCaptureRetryTick;
    bool StagingPrimed, IsClickThrough, WasAnyMouseButtonDown, MouseDownStartedInsideWindow, Disposed, CaptureFailureLogged;
    volatile byte ActiveMinimumClickableAlpha;
    volatile bool CaptureRunning;
    byte LastAlpha = byte.MaxValue;

    /// <summary>Gets or sets the minimum pixel alpha (0-255) that intercepts mouse input instead of passing clicks through.</summary>
    public byte MinimumClickableAlpha
    {
        get => ActiveMinimumClickableAlpha;
        set
        {
            byte previous = ActiveMinimumClickableAlpha;
            ActiveMinimumClickableAlpha = value;
            if (previous != value) Log($"[PixelHitTestEngine] MinimumClickableAlpha changed: {previous} -> {value}.", isRun: IsLogEnabled);
        }
    }

    /// <summary>Creates the D3D11 device and 1x1 ping-pong staging textures for the target top-level window.</summary>
    /// <param name="hwnd">Top-level Win32 window handle.</param>
    /// <param name="windowLeft">Physical screen X origin of the window.</param>
    /// <param name="windowTop">Physical screen Y origin of the window.</param>
    /// <param name="initialMinimumAlpha">Initial alpha threshold from settings.</param>
    public PixelHitTestEngine(HWND hwnd, int windowLeft, int windowTop, byte initialMinimumAlpha)
    {
        WindowHandle = hwnd;
        WindowLeft = windowLeft;
        WindowTop = windowTop;
        ActiveMinimumClickableAlpha = initialMinimumAlpha;
        InitializeD3D();
    }

    /// <summary>Runs one 100 Hz iteration: drains the latest WGC frame, samples one cursor pixel alpha byte, and updates click-through style.</summary>
    public void Tick()
    {
        if (Disposed || PInvoke.IsIconic(WindowHandle)) return;

        bool hasCursor = PInvoke.GetCursorPos(out System.Drawing.Point cursorPoint);
        int localX = hasCursor ? cursorPoint.X - WindowLeft : -1;
        int localY = hasCursor ? cursorPoint.Y - WindowTop : -1;

        UpdateMousePressOrigin();
        if (!CaptureRunning) EnsureCaptureStarted();

        bool gotNewFrame = DrainLatestGpuFrame();
        if (!hasCursor) return;

        bool cursorMoved = localX != LastCursorX || localY != LastCursorY;
        LastCursorX = localX;
        LastCursorY = localY;

        SampleCursorAlpha(localX, localY, cursorMoved, gotNewFrame);
        if (!MouseDownStartedInsideWindow)
        {
            bool shouldPassThrough = LastAlpha < ActiveMinimumClickableAlpha;
            if (shouldPassThrough != IsClickThrough) SetClickThrough(shouldPassThrough);
        }
    }

    /// <summary>Stops GPU capture, clears click-through style, and releases D3D11 COM interfaces and textures.</summary>
    public void Dispose()
    {
        if (Disposed) return;
        Disposed = true;
        CaptureRunning = false;
        try { SetClickThrough(false); }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            Log($"[PixelHitTestEngine] Failed clearing click-through on dispose: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }
        try { CaptureSession?.Dispose(); }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException)
        {
            Log($"[PixelHitTestEngine] Failed disposing CaptureSession: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }
        try { FramePool?.Dispose(); }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException)
        {
            Log($"[PixelHitTestEngine] Failed disposing FramePool: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }
        ReleaseGpuCacheTexture();
        for (int index = 0; index < StagingSlotCount; index++)
        {
            ReleaseComPointer(ref StagingPointers[index]);
            StagingTextures[index] = null;
        }
        ReleaseComPointer(ref D3dContextPointer);
        ReleaseComPointer(ref D3dDevicePointer);
        D3dContext = null;
        D3dDevice = null;
        WinrtDevice = null;
        CaptureItem = null;
    }

    void UpdateMousePressOrigin()
    {
        bool anyButtonDown = IsAnyMouseButtonDown();
        if (anyButtonDown && !WasAnyMouseButtonDown) MouseDownStartedInsideWindow = !IsClickThrough;
        else if (!anyButtonDown) MouseDownStartedInsideWindow = false;
        WasAnyMouseButtonDown = anyButtonDown;
    }

    void SampleCursorAlpha(int localX, int localY, bool cursorMoved, bool gotNewFrame)
    {
        if (GpuCachePointer == 0 || TextureWidth <= 0 || TextureHeight <= 0)
        {
            return;
        }

        if (localX < 0 || localY < 0 || localX >= TextureWidth || localY >= TextureHeight)
        {
            LastAlpha = 0;
            return;
        }

        bool needCopy = cursorMoved || gotNewFrame || !StagingPrimed;
        if (!needCopy && !SlotPending[0] && !SlotPending[1]) return;

        int readSlot = 1 - WriteSlot;
        if (needCopy)
        {
            D3D11_BOX box = new() { left = (uint)localX, top = (uint)localY, front = 0, right = (uint)(localX + 1), bottom = (uint)(localY + 1), back = 1 };
            ContextCopySubresourceRegion(D3dContextPointer, StagingPointers[WriteSlot], GpuCachePointer, in box);
            SlotPending[WriteSlot] = true;
            StagingPrimed = true;
            WriteSlot = readSlot;
            readSlot = WriteSlot;
        }
        else
        {
            readSlot = SlotPending[1 - WriteSlot] ? 1 - WriteSlot : WriteSlot;
        }

        if (!SlotPending[readSlot]) return;
        int hr = ContextMap(D3dContextPointer, StagingPointers[readSlot], (uint)D3D11_MAP.D3D11_MAP_READ, (uint)D3D11_MAP_FLAG.D3D11_MAP_FLAG_DO_NOT_WAIT, out D3D11_MAPPED_SUBRESOURCE mapped);
        if (hr != 0 || mapped.pData is null) return;

        try
        {
            LastAlpha = ((byte*)mapped.pData)[3];
            SlotPending[readSlot] = false;
        }
        finally
        {
            ContextUnmap(D3dContextPointer, StagingPointers[readSlot]);
        }
    }

    bool DrainLatestGpuFrame()
    {
        if (FramePool is null || WinrtDevice is null) return false;
        Direct3D11CaptureFrame? latest = null;
        try
        {
            while (true)
            {
                Direct3D11CaptureFrame? next = FramePool.TryGetNextFrame();
                if (next is null) break;
                latest?.Dispose();
                latest = next;
            }
            if (latest is null) return false;

            SizeInt32 size = latest.ContentSize;
            if (size.Width > 0 && size.Height > 0 && (size.Width != TextureWidth || size.Height != TextureHeight))
            {
                FramePool.Recreate(WinrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
                RecreateGpuCacheTexture(size.Width, size.Height);
            }
            if (GpuCachePointer == 0) return false;

            nint sourceTexture = GetD3D11TextureFromSurface(latest.Surface);
            try
            {
                ContextCopyResource(D3dContextPointer, GpuCachePointer, sourceTexture);
                return true;
            }
            finally
            {
                if (sourceTexture != 0) Marshal.Release(sourceTexture);
            }
        }
        catch (Exception ex)
        {
            Log($"[PixelHitTestEngine] WGC frame error: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
        finally
        {
            latest?.Dispose();
        }
    }

    void InitializeD3D()
    {
        PInvoke.D3D11CreateDevice(
            null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, HMODULE.Null,
            D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            default(ReadOnlySpan<D3D_FEATURE_LEVEL>), PInvoke.D3D11_SDK_VERSION,
            out D3dDevice, out D3D_FEATURE_LEVEL featureLevel, out D3dContext).ThrowOnFailure();

        D3dDevicePointer = Marshal.GetComInterfaceForObject(D3dDevice, typeof(ID3D11Device));
        D3dContextPointer = Marshal.GetComInterfaceForObject(D3dContext, typeof(ID3D11DeviceContext));

        D3D11_TEXTURE2D_DESC stagingDesc = new()
        {
            Width = 1, Height = 1, MipLevels = 1, ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_STAGING, BindFlags = 0,
            CPUAccessFlags = D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ, MiscFlags = 0
        };
        for (int index = 0; index < StagingSlotCount; index++)
        {
            D3dDevice.CreateTexture2D(in stagingDesc, null, out ID3D11Texture2D texture);
            StagingTextures[index] = texture;
            StagingPointers[index] = Marshal.GetComInterfaceForObject(texture, typeof(ID3D11Texture2D));
        }

        IDXGIDevice dxgiDevice = (IDXGIDevice)D3dDevice;
        PInvoke.CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable).ThrowOnFailure();
        nint inspectablePtr = Marshal.GetIUnknownForObject(inspectable);
        try { WinrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectablePtr); }
        finally { Marshal.Release(inspectablePtr); }

        Log($"[PixelHitTestEngine] D3D11 ready; featureLevel={featureLevel}; minAlpha={ActiveMinimumClickableAlpha}.", isRun: IsLogEnabled);
    }

    void EnsureCaptureStarted()
    {
        if (CaptureRunning || Disposed || WinrtDevice is null || Environment.TickCount64 < NextCaptureRetryTick) return;
        try
        {
            CaptureItem = CreateCaptureItemForWindow((nint)WindowHandle);
            if (CaptureItem is null)
            {
                NextCaptureRetryTick = Environment.TickCount64 + CaptureRetryCooldownMs;
                if (!CaptureFailureLogged)
                {
                    CaptureFailureLogged = true;
                    Log("[PixelHitTestEngine] EnsureCaptureStarted failed: CreateCaptureItemForWindow returned null; retrying after cooldown.", LogLevel.Warning, isRun: IsLogEnabled);
                }
                return;
            }

            SizeInt32 size = CaptureItem.Size;
            FramePool = Direct3D11CaptureFramePool.CreateFreeThreaded(WinrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
            CaptureSession = FramePool.CreateCaptureSession(CaptureItem);
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            {
                try { CaptureSession.IsCursorCaptureEnabled = false; }
                catch (Exception ex) when (ex is COMException or NotImplementedException or InvalidOperationException)
                {
                    Log($"[PixelHitTestEngine] Could not disable cursor capture: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
                }
            }
            _ = TryDisableCaptureBorder(CaptureSession);
            CaptureSession.StartCapture();
            CaptureRunning = true;
            NextCaptureRetryTick = 0;
            if (CaptureFailureLogged)
            {
                CaptureFailureLogged = false;
                Log("[PixelHitTestEngine] WGC capture recovered.", isRun: IsLogEnabled);
            }
            Log($"[PixelHitTestEngine] WGC capture started; size={size.Width}x{size.Height}.", isRun: IsLogEnabled);
        }
        catch (Exception ex)
        {
            NextCaptureRetryTick = Environment.TickCount64 + CaptureRetryCooldownMs;
            CleanupPartialCapture();
            if (!CaptureFailureLogged)
            {
                CaptureFailureLogged = true;
                Log($"[PixelHitTestEngine] EnsureCaptureStarted failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }
    }

    void CleanupPartialCapture()
    {
        try { CaptureSession?.Dispose(); }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException or InvalidOperationException) { }
        try { FramePool?.Dispose(); }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException or InvalidOperationException) { }
        CaptureSession = null;
        FramePool = null;
        CaptureItem = null;
    }

    void RecreateGpuCacheTexture(int width, int height)
    {
        ReleaseGpuCacheTexture();
        TextureWidth = width;
        TextureHeight = height;
        StagingPrimed = false;
        SlotPending[0] = false;
        SlotPending[1] = false;

        D3D11_TEXTURE2D_DESC gpuDesc = new()
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = 0, CPUAccessFlags = 0, MiscFlags = 0
        };
        if (D3dDevicePointer == 0) return;
        Marshal.ThrowExceptionForHR(DeviceCreateTexture2D(D3dDevicePointer, in gpuDesc, 0, out GpuCachePointer));
    }

    void ReleaseGpuCacheTexture()
    {
        ReleaseComPointer(ref GpuCachePointer);
    }

    void SetClickThrough(bool enable)
    {
        nint exStyle = PInvoke.GetWindowLongPtr(WindowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        nint flags = (nint)(WINDOW_EX_STYLE.WS_EX_TRANSPARENT | WINDOW_EX_STYLE.WS_EX_LAYERED);
        nint nextStyle = enable ? (exStyle | flags) : (exStyle & ~flags);
        if (nextStyle != exStyle) PInvoke.SetWindowLongPtr(WindowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, nextStyle);
        IsClickThrough = enable;
    }

    static bool IsAnyMouseButtonDown() =>
        (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_LBUTTON) & 0x8000) != 0 ||
        (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_RBUTTON) & 0x8000) != 0 ||
        (PInvoke.GetAsyncKeyState((int)VIRTUAL_KEY.VK_MBUTTON) & 0x8000) != 0;

    static void ReleaseComPointer(ref nint pointer)
    {
        if (pointer != 0)
        {
            Marshal.Release(pointer);
            pointer = 0;
        }
    }

    static bool TryDisableCaptureBorder(GraphicsCaptureSession session)
    {
        try
        {
            IObjectReference objRef = ((IWinRTObject)session).NativeObject;
            Guid session3Iid = CaptureSession3Iid;
            if (objRef.TryAs(session3Iid, out nint session3Ptr) >= 0 && session3Ptr != 0)
            {
                try
                {
                    void** vtable = *(void***)session3Ptr;
                    delegate* unmanaged[Stdcall]<nint, byte, int> putBorderRequired = (delegate* unmanaged[Stdcall]<nint, byte, int>)vtable[7];
                    return putBorderRequired(session3Ptr, 0) >= 0;
                }
                finally { Marshal.Release(session3Ptr); }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException)
        {
            Log($"[PixelHitTestEngine] Could not disable WGC capture border: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }
        return false;
    }

    static GraphicsCaptureItem? CreateCaptureItemForWindow(nint hwnd)
    {
        IGraphicsCaptureItemInterop factory = GraphicsCaptureItem.As<IGraphicsCaptureItemInterop>();
        Guid itemIid = CaptureItemIid;
        if (factory.CreateForWindow(hwnd, in itemIid, out nint itemPtr) != 0 || itemPtr == 0) return null;
        try { return MarshalInterface<GraphicsCaptureItem>.FromAbi(itemPtr); }
        finally { Marshal.Release(itemPtr); }
    }

    static nint GetD3D11TextureFromSurface(IDirect3DSurface surface)
    {
        IDirect3DDxgiInterfaceAccess access = surface.As<IDirect3DDxgiInterfaceAccess>();
        Guid texIid = Texture2DIid;
        Marshal.ThrowExceptionForHR(access.GetInterface(in texIid, out nint texPtr));
        return texPtr;
    }

    static int DeviceCreateTexture2D(nint devicePtr, in D3D11_TEXTURE2D_DESC desc, nint initialData, out nint texturePtr)
    {
        void** vtable = *(void***)devicePtr;
        delegate* unmanaged[Stdcall]<nint, in D3D11_TEXTURE2D_DESC, nint, out nint, int> fn =
            (delegate* unmanaged[Stdcall]<nint, in D3D11_TEXTURE2D_DESC, nint, out nint, int>)vtable[5];
        return fn(devicePtr, in desc, initialData, out texturePtr);
    }

    static void ContextCopySubresourceRegion(nint contextPtr, nint dstPtr, nint srcPtr, in D3D11_BOX box)
    {
        void** vtable = *(void***)contextPtr;
        delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, in D3D11_BOX, void> fn =
            (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, in D3D11_BOX, void>)vtable[46];
        fn(contextPtr, dstPtr, DefaultSubresource, 0, 0, 0, srcPtr, DefaultSubresource, in box);
    }

    static void ContextCopyResource(nint contextPtr, nint dstPtr, nint srcPtr)
    {
        void** vtable = *(void***)contextPtr;
        delegate* unmanaged[Stdcall]<nint, nint, nint, void> fn = (delegate* unmanaged[Stdcall]<nint, nint, nint, void>)vtable[47];
        fn(contextPtr, dstPtr, srcPtr);
    }

    static int ContextMap(nint contextPtr, nint resourcePtr, uint mapType, uint mapFlags, out D3D11_MAPPED_SUBRESOURCE mapped)
    {
        void** vtable = *(void***)contextPtr;
        delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, out D3D11_MAPPED_SUBRESOURCE, int> fn =
            (delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, out D3D11_MAPPED_SUBRESOURCE, int>)vtable[14];
        return fn(contextPtr, resourcePtr, DefaultSubresource, mapType, mapFlags, out mapped);
    }

    static void ContextUnmap(nint contextPtr, nint resourcePtr)
    {
        void** vtable = *(void***)contextPtr;
        delegate* unmanaged[Stdcall]<nint, nint, uint, void> fn = (delegate* unmanaged[Stdcall]<nint, nint, uint, void>)vtable[15];
        fn(contextPtr, resourcePtr, DefaultSubresource);
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureItemInterop
    {
        [PreserveSig] int CreateForWindow(nint window, in Guid iid, out nint result);
    }

    [ComImport, Guid("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig] int GetInterface(in Guid iid, out nint p);
    }
}
#endif
