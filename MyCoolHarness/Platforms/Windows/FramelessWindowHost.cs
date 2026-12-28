#if WINDOWS
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Components.WebView.Maui;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using MyCoolHarness.MainProject.Infrastructure;
using MyCoolHarness.MainProject.Services.Platform;
using Windows.Graphics;
using Windows.Storage.Streams;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.System.WinRT;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;
using WinRT.Interop;
using static MyCoolHarness.MainProject.zTests.Logger;

namespace MyCoolHarness.Platforms.Windows;

/// <summary>Supplies a (0,0,0,0) <c>Windows.UI.Composition</c> brush so the WinUI 3 root swap chain stays per-pixel transparent.</summary>
public sealed partial class TransparentSystemBackdrop : SystemBackdrop
{
    static global::Windows.System.DispatcherQueueController? DispatcherController;
    static global::Windows.UI.Composition.Compositor? WinCompositor;
    static global::Windows.UI.Composition.CompositionColorBrush? TransparentBrush;

    /// <summary>Assigns the zero-alpha color brush to the connecting composition target.</summary>
    /// <param name="connectedTarget">Target supporting system backdrop composition.</param>
    /// <param name="xamlRoot">Associated root XAML visual tree.</param>
    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        if (TransparentBrush is null)
        {
            if (global::Windows.System.DispatcherQueue.GetForCurrentThread() is null)
            {
                DispatcherQueueOptions options = new()
                {
                    dwSize = (uint)Marshal.SizeOf<DispatcherQueueOptions>(),
                    threadType = DISPATCHERQUEUE_THREAD_TYPE.DQTYPE_THREAD_CURRENT,
                    apartmentType = DISPATCHERQUEUE_THREAD_APARTMENTTYPE.DQTAT_COM_STA
                };
                PInvoke.CreateDispatcherQueueController(options, out DispatcherController).ThrowOnFailure();
            }

            WinCompositor ??= new global::Windows.UI.Composition.Compositor();
            TransparentBrush = WinCompositor.CreateColorBrush(global::Windows.UI.Color.FromArgb(0, 0, 0, 0));
        }

        connectedTarget.SystemBackdrop = TransparentBrush;
    }

    /// <summary>Detaches the transparent brush when the composition target disconnects.</summary>
    /// <param name="disconnectedTarget">Disconnecting composition target.</param>
    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        disconnectedTarget.SystemBackdrop = null;
        base.OnTargetDisconnected(disconnectedTarget);
    }
}

/// <summary>Configures the WinUI 3 main window as a frameless per-pixel transparent stage and connects desktop bridge callbacks.</summary>
public static class FramelessWindowHost
{
    const bool IsLogEnabled = true;
    const uint SubclassId = 0x4D434857;
    const uint WmNcUahDrawCaption = 0x00AE;
    const uint WmNcUahDrawFrame = 0x00AF;
    const int HitTestIntervalMs = 10;
    const int MaxTitleBarSearchDepth = 16;

    const WINDOW_STYLE FrameStyleMask =
        WINDOW_STYLE.WS_CAPTION | WINDOW_STYLE.WS_BORDER | WINDOW_STYLE.WS_DLGFRAME |
        WINDOW_STYLE.WS_THICKFRAME | WINDOW_STYLE.WS_MAXIMIZEBOX;
    const WINDOW_STYLE FramelessStyleFlags =
        WINDOW_STYLE.WS_POPUP | WINDOW_STYLE.WS_MINIMIZEBOX | WINDOW_STYLE.WS_SYSMENU;
    const WINDOW_EX_STYLE EdgeExStyleMask =
        WINDOW_EX_STYLE.WS_EX_DLGMODALFRAME | WINDOW_EX_STYLE.WS_EX_WINDOWEDGE |
        WINDOW_EX_STYLE.WS_EX_CLIENTEDGE | WINDOW_EX_STYLE.WS_EX_STATICEDGE;
    const SET_WINDOW_POS_FLAGS FrameRefreshFlags =
        SET_WINDOW_POS_FLAGS.SWP_FRAMECHANGED | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE;

    /// <summary>Gets the native top-level window handle for the attached main window.</summary>
    internal static HWND MainWindowHandle { get; private set; }

    /// <summary>Gets the WinUI 3 dispatcher queue belonging to the main window.</summary>
    internal static DispatcherQueue? MainDispatcherQueue { get; private set; }

    static Microsoft.UI.Xaml.Window? NativeWindow;
    /// <summary>Gets the registered main Blazor <see cref="WebView2"/> control for focus recovery, CDP debug commands, and capture.</summary>
    internal static WebView2? MainWebView { get; private set; }
    /// <summary>Indicates whether the main Blazor <c>CoreWebView2</c> is initialized and available for CDP commands.</summary>
    internal static volatile bool MainWebViewReady;
    static OverlappedPresenter? Presenter;
    static SUBCLASSPROC? SubclassKeepAlive;
    static PixelHitTestEngine? HitTestEngine;
    static CancellationTokenSource? ScanCts;
    static bool BridgeHandlersRegistered;
    static bool Attached;
    static bool Closing;
    static bool TopChromeGuardsAttached;

    static readonly bool IsNoActivateMode = DebugApiServer.HasNoActivateFlag(Environment.GetCommandLineArgs());
    static readonly bool IsNonInteractiveProcess = IsNoActivateMode || Environment.GetCommandLineArgs().Any(static arg =>
        arg.Equals("--probe", StringComparison.OrdinalIgnoreCase) || arg.Equals("--verify", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--smoke", StringComparison.OrdinalIgnoreCase) || arg.Equals("--screenshot", StringComparison.OrdinalIgnoreCase) ||
        arg.Equals("--headless", StringComparison.OrdinalIgnoreCase) || arg.Equals("--noninteractive", StringComparison.OrdinalIgnoreCase));

    /// <summary>Prepares zero-alpha WebView2 background defaults on the MAUI BlazorWebView handler before CoreWebView2 initializes.</summary>
    public static void RegisterBlazorWebViewTransparency()
    {
        BlazorWebViewHandler.BlazorWebViewMapper.PrependToMapping("FramelessTransparentWebView2", static (handler, _) =>
        {
            global::Windows.UI.Color zero = global::Windows.UI.Color.FromArgb(0, 0, 0, 0);
            Microsoft.UI.Xaml.ResourceDictionary resources = Microsoft.UI.Xaml.Application.Current.Resources;
            resources["SolidBackgroundFillColorBase"] = zero;
            resources["SystemColorWindowColor"] = zero;
            handler.PlatformView.DefaultBackgroundColor = zero;
        });
    }

    /// <summary>Registers all Windows desktop and AI Studio bridge handlers once per process.</summary>
    public static void RegisterBridgeHandlers()
    {
        if (BridgeHandlersRegistered)
        {
            return;
        }

        BridgeHandlersRegistered = true;
        DesktopWindowBridge.RegisterChildProcessHandler = static pid => _ = ProcessJobTracker.TryRegisterProcess(pid);
        DesktopWindowBridge.PickFilesHandler = NativeDesktopDialogs.PickFilesAsync;
        DesktopWindowBridge.PickFolderHandler = NativeDesktopDialogs.PickFolderAsync;
        DesktopWindowBridge.ReadClipboardTextHandler = NativeDesktopDialogs.ReadClipboardTextAsync;
        DesktopWindowBridge.WriteClipboardTextHandler = NativeDesktopDialogs.WriteClipboardTextAsync;
        DesktopWindowBridge.ReadClipboardImageHandler = NativeDesktopDialogs.ReadClipboardImageAsync;
        DesktopWindowBridge.CaptureScreenHandler = NativeDesktopDialogs.CaptureScreenAsync;
        DesktopWindowBridge.OpenExternalUrlHandler = NativeDesktopDialogs.OpenExternalUrl;
        DesktopWindowBridge.RestoreMainWindowFocusHandler = RestoreMainWindowFocus;
        DesktopWindowBridge.MinimizeMainWindowHandler = MinimizeMainWindow;
        DesktopWindowBridge.CloseMainWindowHandler = CloseMainWindow;
        DesktopWindowBridge.SetMinimumClickableAlphaHandler = SetMinimumClickableAlpha;
        DesktopWindowBridge.CaptureMainWindowScreenshotHandler = CaptureMainWindowScreenshotAsync;

        AiStudioWebViewHost.RegisterBridgeHandlers();
    }

    /// <summary>Records the main Blazor <see cref="WebView2"/> control for focus recovery and preview screenshot capture.</summary>
    /// <param name="webView">Initialized WinUI 3 WebView2 control.</param>
    public static void RegisterMainWebView(WebView2 webView)
    {
        ArgumentNullException.ThrowIfNull(webView);
        MainWebView = webView;
        MainWebViewReady = webView.CoreWebView2 is not null;
        StripTopChromeFromAncestors(webView);
        webView.SizeChanged += static (sender, _) => { if (sender is WebView2 wv) StripTopChromeFromAncestors(wv); };
        if (NativeWindow is not null) CollapseMauiTitleBarIfPresent(NativeWindow);
    }

    /// <summary>Transforms the MAUI WinUI 3 window into a borderless transparent full-workarea stage and starts pixel hit-testing.</summary>
    /// <param name="nativeWindow">Native WinUI 3 window created by MAUI.</param>
    public static void AttachWindow(Microsoft.UI.Xaml.Window nativeWindow)
    {
        ArgumentNullException.ThrowIfNull(nativeWindow);
        if (Attached)
        {
            return;
        }

        Attached = true;
        Stopwatch watch = Stopwatch.StartNew();

        NativeWindow = nativeWindow;
        MainDispatcherQueue = nativeWindow.DispatcherQueue;
        AiStudioWebViewHost.CaptureMainDispatcherQueue(nativeWindow.DispatcherQueue);

        MainWindowHandle = new HWND(WindowNative.GetWindowHandle(nativeWindow));
        nint mainHwndPtr = (nint)MainWindowHandle;
        WindowId windowId = Win32Interop.GetWindowIdFromWindow(mainHwndPtr);
        AppWindow appWindow = AppWindow.GetFromWindowId(windowId);
        Presenter = appWindow.Presenter as OverlappedPresenter;
        RectInt32 workArea = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary)?.WorkArea
            ?? new RectInt32(0, 0, 1920, 1032);

        ApplyFramelessStyles(nativeWindow, appWindow, workArea);
        if (IsNoActivateMode) nativeWindow.Activated += static (_, _) => DebugApiServer.PushWindowToBottom(MainWindowHandle);
        nativeWindow.DispatcherQueue.TryEnqueue(() => CollapseMauiTitleBarIfPresent(nativeWindow));
        nativeWindow.Closed += static (_, _) => Shutdown();

        HitTestEngine = new PixelHitTestEngine(MainWindowHandle, workArea.X, workArea.Y, Settings.MinimumClickableAlpha.Value);
        StartHitTestLoop();

        watch.Stop();
        Log($"[FramelessWindowHost] Attached in {watch.Elapsed.TotalMilliseconds:F1}ms; hwnd=0x{mainHwndPtr.ToInt64():X}; workArea={workArea.Width}x{workArea.Height}; minAlpha={Settings.MinimumClickableAlpha.Value}.", isRun: IsLogEnabled);
    }

    /// <summary>Restores, foregrounds, and focuses the main window and Blazor WebView2 in interactive mode only.</summary>
    public static void RestoreMainWindowFocus()
    {
        if (IsNonInteractiveProcess || MainWindowHandle.IsNull || Closing) return;
        if (PInvoke.IsIconic(MainWindowHandle)) PInvoke.ShowWindow(MainWindowHandle, SHOW_WINDOW_CMD.SW_RESTORE);
        PInvoke.SetForegroundWindow(MainWindowHandle);
        MainDispatcherQueue?.TryEnqueue(static () =>
        {
            if (MainWebView is null || MainWindowHandle.IsNull) return;
            _ = MainWebView.Focus(FocusState.Programmatic);
            HWND childFocusTarget = FindFirstChromeChild(MainWindowHandle);
            PInvoke.SetFocus(childFocusTarget.IsNull ? MainWindowHandle : childFocusTarget);
        });
    }

    /// <summary>Minimizes the main desktop window.</summary>
    public static void MinimizeMainWindow()
    {
        if (!MainWindowHandle.IsNull && !Closing) PInvoke.ShowWindow(MainWindowHandle, SHOW_WINDOW_CMD.SW_MINIMIZE);
    }

    /// <summary>Closes the main desktop window on its UI dispatcher thread.</summary>
    public static void CloseMainWindow()
    {
        if (MainDispatcherQueue is null || NativeWindow is null) return;
        MainDispatcherQueue.TryEnqueue(static () => NativeWindow?.Close());
    }

    /// <summary>Updates the live alpha hit-test threshold on the active <see cref="PixelHitTestEngine"/>.</summary>
    /// <param name="alpha">Minimum alpha byte (0-255) that intercepts mouse clicks.</param>
    public static void SetMinimumClickableAlpha(byte alpha)
    {
        if (HitTestEngine is not null) HitTestEngine.MinimumClickableAlpha = alpha;
    }

    /// <summary>Captures the main Blazor WebView2 surface to a PNG file via <c>CoreWebView2.CapturePreviewAsync</c> without stealing focus.</summary>
    /// <param name="outputPngPath">Destination PNG file path.</param>
    /// <returns>True when the PNG was written successfully; otherwise false.</returns>
    public static async Task<bool> CaptureMainWindowScreenshotAsync(string outputPngPath)
    {
        if (string.IsNullOrWhiteSpace(outputPngPath) || MainDispatcherQueue is null || Closing) return false;
        string fullPath = Path.GetFullPath(outputPngPath);
        if (Path.GetDirectoryName(fullPath) is { Length: > 0 } directory) Directory.CreateDirectory(directory);

        byte[]? pngBytes = await AiStudioSessionWindow.RunOnDispatcherAsync<byte[]?>(MainDispatcherQueue, static async () =>
        {
            CoreWebView2? core = MainWebView?.CoreWebView2;
            if (core is null) return null;
            using InMemoryRandomAccessStream stream = new();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream).AsTask();
            stream.Seek(0);
            using DataReader reader = new(stream.GetInputStreamAt(0));
            uint length = (uint)stream.Size;
            await reader.LoadAsync(length).AsTask();
            byte[] buffer = new byte[length];
            reader.ReadBytes(buffer);
            return buffer;
        });

        if (pngBytes is null || pngBytes.Length == 0)
        {
            Log($"[FramelessWindowHost] Preview screenshot returned no data for '{fullPath}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }

        await File.WriteAllBytesAsync(fullPath, pngBytes);
        Log($"[FramelessWindowHost] Saved preview screenshot ({pngBytes.Length} bytes) to '{fullPath}'.", isRun: IsLogEnabled);
        return true;
    }

    static unsafe void ApplyFramelessStyles(Microsoft.UI.Xaml.Window nativeWindow, AppWindow appWindow, RectInt32 workArea)
    {
        SubclassKeepAlive = WndSubclassProc;
        PInvoke.SetWindowSubclass(MainWindowHandle, SubclassKeepAlive, SubclassId, 0);

        nativeWindow.SystemBackdrop = new TransparentSystemBackdrop();
        if (nativeWindow.ExtendsContentIntoTitleBar)
        {
            nativeWindow.SetTitleBar(null);
            nativeWindow.ExtendsContentIntoTitleBar = false;
        }

        if (appWindow.TitleBar.ExtendsContentIntoTitleBar)
        {
            appWindow.TitleBar.ExtendsContentIntoTitleBar = false;
        }

        if (Presenter is not null)
        {
            Presenter.SetBorderAndTitleBar(hasBorder: false, hasTitleBar: false);
            Presenter.IsResizable = false;
            Presenter.IsMaximizable = false;
            Presenter.IsMinimizable = true;
        }

        nint style = PInvoke.GetWindowLongPtr(MainWindowHandle, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
        nint nextStyle = (style & ~unchecked((nint)FrameStyleMask)) | unchecked((nint)FramelessStyleFlags);
        PInvoke.SetWindowLongPtr(MainWindowHandle, WINDOW_LONG_PTR_INDEX.GWL_STYLE, nextStyle);

        nint exStyle = PInvoke.GetWindowLongPtr(MainWindowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        PInvoke.SetWindowLongPtr(MainWindowHandle, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE, exStyle & ~unchecked((nint)EdgeExStyleMask));

        HRGN emptyRegion = PInvoke.CreateRectRgn(-2, -2, -1, -1);
        DWM_BLURBEHIND blurBehind = new()
        {
            dwFlags = PInvoke.DWM_BB_ENABLE | PInvoke.DWM_BB_BLURREGION,
            fEnable = true,
            hRgnBlur = emptyRegion
        };
        _ = PInvoke.DwmEnableBlurBehindWindow(MainWindowHandle, in blurBehind);
        if (!emptyRegion.IsNull)
        {
            PInvoke.DeleteObject(emptyRegion);
        }

        int ncrpDisabled = (int)DWMNCRENDERINGPOLICY.DWMNCRP_DISABLED;
        PInvoke.DwmSetWindowAttribute(MainWindowHandle, DWMWINDOWATTRIBUTE.DWMWA_NCRENDERING_POLICY, &ncrpDisabled, sizeof(int));
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            int doNotRound = (int)DWM_WINDOW_CORNER_PREFERENCE.DWMWCP_DONOTROUND;
            uint borderNone = PInvoke.DWMWA_COLOR_NONE;
            PInvoke.DwmSetWindowAttribute(MainWindowHandle, DWMWINDOWATTRIBUTE.DWMWA_WINDOW_CORNER_PREFERENCE, &doNotRound, sizeof(int));
            PInvoke.DwmSetWindowAttribute(MainWindowHandle, DWMWINDOWATTRIBUTE.DWMWA_BORDER_COLOR, &borderNone, sizeof(uint));
        }

        string iconPath = Path.Combine(AppContext.BaseDirectory, "icon.ico");
        if (File.Exists(iconPath))
        {
            try { appWindow.SetIcon(iconPath); }
            catch (Exception ex) when (ex is COMException or ArgumentException or IOException) { Log($"[FramelessWindowHost] Failed setting window icon '{iconPath}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); }
        }

        appWindow.MoveAndResize(workArea);
        DebugApiServer.ApplyWindowPosition(MainWindowHandle, workArea, FrameRefreshFlags);
    }

    static void StartHitTestLoop()
    {
        ScanCts = new CancellationTokenSource();
        CancellationToken ct = ScanCts.Token;
        _ = Task.Run(async () =>
        {
            using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(HitTestIntervalMs));
            try
            {
                while (!ct.IsCancellationRequested && await timer.WaitForNextTickAsync(ct))
                {
                    HitTestEngine?.Tick();
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Log("[FramelessWindowHost] Hit-test loop stopped on cancellation.", LogLevel.Info, isRun: IsLogEnabled);
            }
            catch (Exception ex)
            {
                Log($"[FramelessWindowHost] Hit-test loop error: {ex.Message}", LogLevel.Error, isRun: IsLogEnabled);
            }
        }, ct);
    }

    static void CollapseMauiTitleBarIfPresent(Microsoft.UI.Xaml.Window nativeWindow)
    {
        nativeWindow.ExtendsContentIntoTitleBar = false;
        if (nativeWindow.Content is not DependencyObject root) return;
        CollapseTitleBarRecursive(root, 0);
        if (root is not FrameworkElement element) return;

        void OnLayoutOrLoaded(object? sender, object args)
        {
            nativeWindow.ExtendsContentIntoTitleBar = false;
            if (CollapseTitleBarRecursive(element, 0))
            {
                element.Loaded -= OnLoaded;
                element.LayoutUpdated -= OnLayoutOrLoaded;
            }
        }

        void OnLoaded(object sender, RoutedEventArgs args) => OnLayoutOrLoaded(sender, args);
        element.Loaded += OnLoaded;
        element.LayoutUpdated += OnLayoutOrLoaded;
    }

    static void StripTopChromeFromAncestors(DependencyObject leaf)
    {
        bool attachGuards = !TopChromeGuardsAttached;
        TopChromeGuardsAttached = true;
        DependencyObject? current = leaf;
        while (current is not null)
        {
            DependencyObject? parent = VisualTreeHelper.GetParent(current);
            if (current is FrameworkElement elem)
            {
                ZeroTopOffsets(elem);
                if (attachGuards) AttachTopOffsetGuard(elem);
                if (elem.Name.Equals("ContentGrid", StringComparison.Ordinal) && parent is Microsoft.UI.Xaml.Controls.Border pb)
                {
                    Log($"[FramelessWindowHost] ContentGrid M={elem.Margin} H={elem.ActualHeight:F0}; ParentBorder P={pb.Padding} BT={pb.BorderThickness} H={pb.ActualHeight:F0}", isRun: IsLogEnabled);
                }
            }
            if (parent is Microsoft.UI.Xaml.Controls.Grid grid && current is FrameworkElement childElem)
            {
                int row = Microsoft.UI.Xaml.Controls.Grid.GetRow(childElem);
                for (int r = 0; r < row && r < grid.RowDefinitions.Count; r++) { grid.RowDefinitions[r].Height = new Microsoft.UI.Xaml.GridLength(0); grid.RowDefinitions[r].MinHeight = 0; grid.RowDefinitions[r].MaxHeight = 0; }
            }
            if (parent is NavigationView navView) { navView.IsTitleBarAutoPaddingEnabled = false; navView.AlwaysShowHeader = false; navView.Header = null; }
            current = parent;
        }
    }

    static void ZeroTopOffsets(FrameworkElement elem)
    {
        if (elem.Margin.Top > 0) elem.Margin = new Microsoft.UI.Xaml.Thickness(elem.Margin.Left, 0, elem.Margin.Right, elem.Margin.Bottom);
        if (elem is Control ctrl && ctrl.Padding.Top > 0) ctrl.Padding = new Microsoft.UI.Xaml.Thickness(ctrl.Padding.Left, 0, ctrl.Padding.Right, ctrl.Padding.Bottom);
        if (elem is Microsoft.UI.Xaml.Controls.Border border)
        {
            if (border.Padding.Top > 0) border.Padding = new Microsoft.UI.Xaml.Thickness(border.Padding.Left, 0, border.Padding.Right, border.Padding.Bottom);
            if (border.BorderThickness.Top > 0) border.BorderThickness = new Microsoft.UI.Xaml.Thickness(border.BorderThickness.Left, 0, border.BorderThickness.Right, border.BorderThickness.Bottom);
        }
    }

    static void AttachTopOffsetGuard(FrameworkElement elem)
    {
        _ = elem.RegisterPropertyChangedCallback(FrameworkElement.MarginProperty, static (d, _) => { if (d is FrameworkElement f) ZeroTopOffsets(f); });
        if (elem is Control) _ = elem.RegisterPropertyChangedCallback(Control.PaddingProperty, static (d, _) => { if (d is FrameworkElement f) ZeroTopOffsets(f); });
        if (elem is Microsoft.UI.Xaml.Controls.Border) _ = elem.RegisterPropertyChangedCallback(Microsoft.UI.Xaml.Controls.Border.PaddingProperty, static (d, _) => { if (d is FrameworkElement f) ZeroTopOffsets(f); });
    }

    static bool CollapseTitleBarRecursive(DependencyObject node, int depth)
    {
        if (depth > MaxTitleBarSearchDepth) return false;
        bool stripped = false;
        if (node is NavigationView navView)
        {
            navView.IsTitleBarAutoPaddingEnabled = false;
            navView.IsPaneToggleButtonVisible = false;
            navView.IsBackButtonVisible = NavigationViewBackButtonVisible.Collapsed;
            navView.AlwaysShowHeader = false;
            navView.Header = null;
            navView.Padding = new Microsoft.UI.Xaml.Thickness(0);
            navView.Margin = new Microsoft.UI.Xaml.Thickness(0);
            stripped = true;
        }
        else if (node is FrameworkElement element &&
            (element.Name.Equals("AppTitleBarContainer", StringComparison.Ordinal) ||
             element.Name.Equals("AppTitleBar", StringComparison.Ordinal) ||
             element.Name.Equals("AppTitleBarContentControl", StringComparison.Ordinal) ||
             element.Name.Equals("TopNavArea", StringComparison.Ordinal)))
        {
            element.Visibility = Microsoft.UI.Xaml.Visibility.Collapsed;
            element.Height = 0;
            element.MinHeight = 0;
            element.Margin = new Microsoft.UI.Xaml.Thickness(0);
            stripped = true;
        }

        int childCount = VisualTreeHelper.GetChildrenCount(node);
        for (int index = 0; index < childCount; index++)
        {
            if (CollapseTitleBarRecursive(VisualTreeHelper.GetChild(node, index), depth + 1)) stripped = true;
        }

        return stripped;
    }

    static HWND FindFirstChromeChild(HWND parent)
    {
        HWND found = HWND.Null;
        PInvoke.EnumChildWindows(parent, (child, _) =>
        {
            if (!PInvoke.IsWindowVisible(child)) return true;
            Span<char> className = stackalloc char[64];
            int length = PInvoke.GetClassName(child, className);
            if (length > 0 && className[..length].StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal))
            {
                found = child;
                return false;
            }
            return true;
        }, new LPARAM(0));
        return found;
    }

    static unsafe LRESULT WndSubclassProc(HWND hWnd, uint uMsg, WPARAM wParam, LPARAM lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg is PInvoke.WM_NCCALCSIZE or PInvoke.WM_NCPAINT or WmNcUahDrawCaption or WmNcUahDrawFrame) return new LRESULT(0);
        if (uMsg == PInvoke.WM_NCACTIVATE) return new LRESULT(1);

        if (uMsg is PInvoke.WM_SETTEXT or PInvoke.WM_SETICON)
        {
            nint previousStyle = PInvoke.GetWindowLongPtr(hWnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE);
            nint visibleBit = (nint)WINDOW_STYLE.WS_VISIBLE;
            bool wasVisible = (previousStyle & visibleBit) != 0;
            if (wasVisible) PInvoke.SetWindowLongPtr(hWnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE, previousStyle & ~visibleBit);
            LRESULT result = PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);
            if (wasVisible) PInvoke.SetWindowLongPtr(hWnd, WINDOW_LONG_PTR_INDEX.GWL_STYLE, previousStyle);
            return result;
        }

        if (uMsg == PInvoke.WM_ERASEBKGND)
        {
            if (wParam.Value != 0 && PInvoke.GetClientRect(hWnd, out RECT clientRect))
                PInvoke.PatBlt(new HDC((nint)wParam.Value), 0, 0, clientRect.right - clientRect.left, clientRect.bottom - clientRect.top, ROP_CODE.BLACKNESS);
            return new LRESULT(1);
        }

        if (uMsg == PInvoke.WM_STYLECHANGING && (int)wParam.Value == (int)WINDOW_LONG_PTR_INDEX.GWL_STYLE)
        {
            STYLESTRUCT* change = (STYLESTRUCT*)lParam.Value;
            change->styleNew = (change->styleNew & ~(uint)FrameStyleMask) | (uint)FramelessStyleFlags;
        }

        return PInvoke.DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    static void Shutdown()
    {
        if (Closing) return;
        Closing = true;
        MainWebViewReady = false;
        DebugApiServer.StopActive();
        ScanCts?.Cancel();
        HitTestEngine?.Dispose();
        HitTestEngine = null;
        if (!MainWindowHandle.IsNull && SubclassKeepAlive is not null)
        {
            try
            {
                if (!PInvoke.RemoveWindowSubclass(MainWindowHandle, SubclassKeepAlive, SubclassId))
                    Log("[FramelessWindowHost] RemoveWindowSubclass returned false during shutdown.", LogLevel.Warning, isRun: IsLogEnabled);
            }
            catch (ExternalException ex)
            {
                Log($"[FramelessWindowHost] Failed removing window subclass: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }

        AiStudioWebViewHost.CloseAllWindowsSynchronously();
        ProcessJobTracker.Dispose();
        Log("[FramelessWindowHost] Shutdown completed.", isRun: IsLogEnabled);
    }
}
#endif
