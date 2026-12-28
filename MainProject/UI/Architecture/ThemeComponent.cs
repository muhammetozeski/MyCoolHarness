using Microsoft.AspNetCore.Components;
using MyCoolHarness.MainProject.Constants.ThemeConstants;

namespace MyCoolHarness.MainProject.UI.Layout.Architecture;

/// <summary>Receives the root palette so existing control and CSS instances re-render without losing their state.</summary>
public class ThemeComponent : ComponentBase
{
    /// <summary>Cascaded active theme palette propagated from <c>MainLayout</c>.</summary>
    [CascadingParameter] public AppTheme? ActiveTheme { get; set; }
}
