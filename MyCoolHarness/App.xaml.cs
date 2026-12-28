using MyCoolHarness.MainProject.Constants;
using MyCoolHarness.MainProject.Infrastructure;
#if WINDOWS
using MyCoolHarness.Platforms.Windows;
#endif

namespace MyCoolHarness;

/// <summary>Root MAUI application class creating the frameless desktop window and coordinating shutdown cleanup.</summary>
public partial class App : Application
{
    /// <summary>Initializes MAUI application resources and guarantees portable infrastructure initialization.</summary>
    public App()
    {
        InitializeComponent();
        ApplicationServices.Initialize();
#if WINDOWS
        FramelessWindowHost.RegisterBridgeHandlers();
        _ = DebugApiServer.TryStartFromCommandLine(Environment.GetCommandLineArgs());
#endif
    }

    /// <summary>Creates the primary desktop window and attaches the Windows frameless host when its platform view is ready.</summary>
    /// <param name="activationState">Optional OS activation state.</param>
    /// <returns>The configured primary MAUI <see cref="Window"/>.</returns>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        Window window = new(new MainPage()) { Title = AppConstants.AppTitle };
#if WINDOWS
        window.Created += static (sender, _) => TryAttachNativeWindow(sender as Window);
        window.HandlerChanged += static (sender, _) => TryAttachNativeWindow(sender as Window);
        window.Destroying += static (_, _) =>
        {
            DebugApiServer.StopActive();
            AiStudioWebViewHost.CloseAllWindowsSynchronously();
            ProcessJobTracker.Dispose();
        };
#endif
        return window;
    }

#if WINDOWS
    static void TryAttachNativeWindow(Window? mauiWindow)
    {
        if (mauiWindow?.Handler?.PlatformView is Microsoft.UI.Xaml.Window nativeWindow)
        {
            FramelessWindowHost.AttachWindow(nativeWindow);
        }
    }
#endif
}
