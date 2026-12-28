using MyCoolHarness.MainProject.Constants.ThemeConstants;

namespace MyCoolHarness.MainProject.UI.Elements.Core;

/// <summary>Owns transient popup and tooltip interaction state for one rendered layout.</summary>
public sealed class PopupScope
{
    object? TooltipOwner;
    Action? CloseTooltip;

    /// <summary>Gets or sets whether the last navigation interaction came from keyboard Tab focus.</summary>
    public bool KeyboardNavigation { get; set; }

    /// <summary>Gets whether hover/focus tooltips are currently enabled in this layout.</summary>
    public bool TooltipsEnabled { get; private set; } = true;

    /// <summary>Gets the delay in milliseconds before a tooltip opens.</summary>
    public int TooltipDelay { get; private set; } = AppMeasures.Tooltip.OpenDelay;

    /// <summary>Gets the fade-in duration in milliseconds for opened tooltips.</summary>
    public int TooltipFade { get; private set; } = AppMeasures.Tooltip.FadeDuration;

    /// <summary>Updates tooltip enablement and timing overrides for this layout.</summary>
    /// <param name="enabled">Whether tooltips should appear.</param>
    /// <param name="delayMilliseconds">Non-negative open delay in milliseconds.</param>
    /// <param name="fadeMilliseconds">Non-negative fade duration in milliseconds.</param>
    public void ConfigureTooltips(bool enabled, int delayMilliseconds, int fadeMilliseconds)
    {
        if (delayMilliseconds < 0 || fadeMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(delayMilliseconds));
        if (TooltipsEnabled == enabled && TooltipDelay == delayMilliseconds && TooltipFade == fadeMilliseconds) return;
        TooltipsEnabled = enabled;
        TooltipDelay = delayMilliseconds;
        TooltipFade = fadeMilliseconds;
        DismissTooltip();
    }

    /// <summary>Gets the monotonically increasing counter incremented on every dismissal interaction.</summary>
    public long InteractionVersion { get; private set; }

    /// <summary>Raised when the viewport resizes or scrolls so anchored popups can dismiss or reposition.</summary>
    public event Action? ViewportChanged;

    /// <summary>Marks the specified tooltip owner as active and closes any previously active tooltip.</summary>
    /// <param name="owner">Tooltip instance claiming ownership.</param>
    /// <param name="close">Callback invoked to hide that tooltip when superseded.</param>
    public void ActivateTooltip(object owner, Action close)
    {
        if (TooltipOwner == owner) return;
        Action? previous = CloseTooltip;
        TooltipOwner = owner;
        CloseTooltip = close;
        previous?.Invoke();
    }

    /// <summary>Releases active tooltip ownership when the owning tooltip closes itself.</summary>
    /// <param name="owner">Tooltip instance releasing ownership.</param>
    public void ReleaseTooltip(object owner)
    {
        if (TooltipOwner == owner)
        {
            TooltipOwner = null;
            CloseTooltip = null;
        }
    }

    /// <summary>Dismisses any currently visible tooltip in this layout.</summary>
    public void DismissTooltip()
    {
        InteractionVersion++;
        Action? close = CloseTooltip;
        TooltipOwner = null;
        CloseTooltip = null;
        close?.Invoke();
    }

    /// <summary>Dismisses tooltips and notifies anchored popups that the viewport geometry changed.</summary>
    public void Resize()
    {
        DismissTooltip();
        ViewportChanged?.Invoke();
    }
}
