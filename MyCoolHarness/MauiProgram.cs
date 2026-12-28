using Microsoft.Extensions.Logging;
using MyCoolHarness.MainProject.Infrastructure;

namespace MyCoolHarness
{
    /// <summary>
    /// Configures and builds the MAUI Blazor Hybrid desktop application host.
    /// </summary>
    public static class MauiProgram
    {
        /// <summary>Creates the configured <see cref="MauiApp"/> instance and initializes portable infrastructure.</summary>
        /// <returns>The initialized MAUI application instance.</returns>
        public static MauiApp CreateMauiApp()
        {
            ApplicationServices.Initialize();

            MauiAppBuilder builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .ConfigureFonts(static fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                });

            builder.Services.AddMauiBlazorWebView();

#if DEBUG
            builder.Services.AddBlazorWebViewDeveloperTools();
            builder.Logging.AddDebug();
#endif

            return builder.Build();
        }
    }
}
