namespace MyCoolHarness
{
    /// <summary>
    /// Root MAUI application class creating the primary desktop window.
    /// </summary>
    public partial class App : Application
    {
        /// <summary>Initializes the MAUI application resources.</summary>
        public App()
        {
            InitializeComponent();
        }

        /// <inheritdoc />
        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new MainPage()) { Title = "MyCoolHarness" };
        }
    }
}
