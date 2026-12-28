using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;

namespace MyCoolHarness.MainProject.UI.Layout.Architecture
{
    /// <summary>Base layout component providing shared theme propagation, navigation tracking, and error recovery for pages.</summary>
    public partial class PageBase : LayoutComponentBase, IDisposable
    {
        /// <summary>Cascaded active theme palette propagated from <c>MainLayout</c>.</summary>
        [CascadingParameter] public MyCoolHarness.MainProject.Constants.ThemeConstants.AppTheme? ActiveTheme { get; set; }

        /// <summary>Injected Blazor navigation manager.</summary>
        [Inject] public NavigationManager? NavManager { get; set; }

        /// <summary>Gets whether navigation away from this page instance has occurred.</summary>
        public bool HasNavigatedAway { get; private set; }

        /// <summary>Optional route-level flag reserving authentication guard behavior.</summary>
        [Parameter] public bool RequireAuth { get; set; }

        /// <summary>Optional route-level flag reserving onboarding guard behavior.</summary>
        [Parameter] public bool RequireOnboarding { get; set; }

        /// <inheritdoc />
        protected override void OnInitialized()
        {
            if (NavManager is not null) NavManager.LocationChanged += OnLocationChanged;
        }

        /// <summary>Records navigation away without leaving an anonymous event subscription behind.</summary>
        void OnLocationChanged(object? sender, LocationChangedEventArgs args) => HasNavigatedAway = true;

        /// <summary>Releases navigation ownership when a page instance is retired.</summary>
        public virtual void Dispose()
        {
            if (NavManager is not null) NavManager.LocationChanged -= OnLocationChanged;
        }

        /// <summary>Forces a clean reload back to the root route after an unhandled page error.</summary>
        protected void RecoverFromError()
        {
            NavManager?.NavigateTo("/", true);
        }
    }
}
