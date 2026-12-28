namespace MyCoolHarness.WinUI
{
    /// <summary>
    /// Provides WinUI 3 application entry behavior for the Windows desktop host.
    /// </summary>
    public partial class App : MauiWinUIApplication
    {
        /// <summary>
        /// Initializes the singleton WinUI application object as the first authored code executed on Windows.
        /// </summary>
        public App()
        {
            this.InitializeComponent();
        }

        /// <inheritdoc />
        protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();
    }
}
