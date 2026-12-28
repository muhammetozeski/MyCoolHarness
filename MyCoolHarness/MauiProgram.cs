using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using MyCoolHarness.MainProject.Infrastructure;
#if WINDOWS
using MyCoolHarness.Platforms.Windows;
#endif

namespace MyCoolHarness;

/// <summary>Configures and builds the MAUI Blazor Hybrid desktop application host.</summary>
public static class MauiProgram
{
    /// <summary>Creates the configured <see cref="MauiApp"/> instance, initializes portable services, and binds platform bridges.</summary>
    /// <returns>The initialized MAUI application instance.</returns>
    public static MauiApp CreateMauiApp()
    {
        ApplicationServices.Initialize();
#if WINDOWS
        FramelessWindowHost.RegisterBlazorWebViewTransparency();
        FramelessWindowHost.RegisterBridgeHandlers();
#endif

        MauiAppBuilder builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(static fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            })
            .ConfigureLifecycleEvents(static events =>
            {
#if WINDOWS
                events.AddWindows(static windows =>
                {
                    windows.OnWindowCreated(FramelessWindowHost.AttachWindow);
                });
#endif
            });

        builder.Services.AddMauiBlazorWebView();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
