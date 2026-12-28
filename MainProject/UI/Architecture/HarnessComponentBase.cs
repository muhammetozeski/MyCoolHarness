using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.Services.State;

namespace MyCoolHarness.MainProject.UI.Layout.Architecture;

/// <summary>
/// Base component inheriting <see cref="ThemeComponent"/> that re-renders when workspace state or UI language changes.
/// </summary>
public class HarnessComponentBase : ThemeComponent, IDisposable
{
    bool _subscribed;

    /// <inheritdoc />
    protected override void OnInitialized()
    {
        if (_subscribed)
        {
            return;
        }

        HarnessWorkspaceStore.Shared.StateChanged += HandleExternalStateChanged;
        LocManager.LanguageChanged += HandleExternalStateChanged;
        _subscribed = true;
    }

    /// <summary>Unsubscribes from workspace state and language change notifications.</summary>
    public virtual void Dispose()
    {
        if (!_subscribed)
        {
            return;
        }

        HarnessWorkspaceStore.Shared.StateChanged -= HandleExternalStateChanged;
        LocManager.LanguageChanged -= HandleExternalStateChanged;
        _subscribed = false;
    }

    void HandleExternalStateChanged() => _ = InvokeAsync(StateHasChanged);
}
