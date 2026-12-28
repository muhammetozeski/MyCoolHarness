using Microsoft.AspNetCore.Components.WebView;
using MyCoolHarness.MainProject.Infrastructure;
using MyCoolHarness.MainProject.Services.Platform;
using static MyCoolHarness.MainProject.zTests.Logger;
#if WINDOWS
using Microsoft.Web.WebView2.Core;
using MyCoolHarness.Platforms.Windows;
#endif

namespace MyCoolHarness;

/// <summary>Hosts the primary offline-locked BlazorWebView surface and enforces profile isolation from AI Studio WebView2 windows.</summary>
public partial class MainPage : ContentPage
{
    const bool IsLogEnabled = true;

    const string OfflineBrowserArguments =
        "--host-resolver-rules=\"MAP * ~NOTFOUND , EXCLUDE 0.0.0.0, EXCLUDE 0.0.0.1, EXCLUDE 127.0.0.1, EXCLUDE localhost\" " +
        "--disable-background-networking " +
        "--disable-component-update " +
        "--disable-default-apps " +
        "--disable-domain-reliability " +
        "--disable-sync " +
        "--disable-breakpad " +
        "--disable-client-side-phishing-detection " +
        "--no-pings " +
        "--metrics-recording-only " +
        "--no-first-run";

    /// <summary>Initializes the page and its XAML BlazorWebView component tree.</summary>
    public MainPage()
    {
        InitializeComponent();
    }

    void OnBlazorWebViewInitializing(object? sender, BlazorWebViewInitializingEventArgs e)
    {
#if WINDOWS
        Directory.CreateDirectory(AppPaths.BlazorWebViewCacheDirectory);
        Environment.SetEnvironmentVariable("WEBVIEW2_USER_DATA_FOLDER", AppPaths.BlazorWebViewCacheDirectory, EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", "0", EnvironmentVariableTarget.Process);
        Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", OfflineBrowserArguments, EnvironmentVariableTarget.Process);
        Log($"[MainPage] Configured isolated offline BlazorWebView cache at '{AppPaths.BlazorWebViewCacheDirectory}'.", isRun: IsLogEnabled);
#endif
    }

    void OnBlazorWebViewInitialized(object? sender, BlazorWebViewInitializedEventArgs e)
    {
#if WINDOWS
        // Clear immediately after BlazorWebView initializes so AiStudioWebViewHost never hits 0x8007139F.
        AiStudioWebViewHost.ClearWebView2ProcessEnvironmentVariables();

        e.WebView.DefaultBackgroundColor = global::Windows.UI.Color.FromArgb(0, 0, 0, 0);
        FramelessWindowHost.RegisterMainWebView(e.WebView);

        CoreWebView2? core = e.WebView.CoreWebView2;
        if (core is null)
        {
            return;
        }

        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigationStarting += OnCoreNavigationStarting;
        core.NewWindowRequested += OnCoreNewWindowRequested;
        Log("[MainPage] BlazorWebView initialized and process WebView2 env vars cleared.", isRun: IsLogEnabled);
#endif
    }

    void OnUrlLoading(object? sender, UrlLoadingEventArgs e)
    {
        if (IsAllowedLocalNavigation(e.Url))
        {
            return;
        }

        e.UrlLoadingStrategy = UrlLoadingStrategy.CancelLoad;
        _ = DesktopWindowBridge.OpenExternalUrl(e.Url.AbsoluteUri);
    }

#if WINDOWS
    static void OnCoreNavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out Uri? uri) && IsAllowedLocalNavigation(uri))
        {
            return;
        }

        args.Cancel = true;
        _ = DesktopWindowBridge.OpenExternalUrl(args.Uri);
    }

    static void OnCoreNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        _ = DesktopWindowBridge.OpenExternalUrl(args.Uri);
    }
#endif

    static bool IsAllowedLocalNavigation(Uri? uri)
    {
        if (uri is null)
        {
            return false;
        }

        if (uri.Scheme.Equals("about", StringComparison.OrdinalIgnoreCase) &&
            uri.AbsoluteUri.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!uri.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string host = uri.DnsSafeHost;
        return host.Equals("0.0.0.0", StringComparison.Ordinal) ||
               host.Equals("0.0.0.1", StringComparison.Ordinal);
    }
}
