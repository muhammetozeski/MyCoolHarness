namespace MyCoolHarness.MainProject.UI.Elements.Core;

/// <summary>Selects a shared control's standard surface, compact flat surface, or caller-owned bare presentation.</summary>
public enum ControlAppearance
{
    /// <summary>Default themed surface with full visual decoration.</summary>
    Standard,

    /// <summary>Dense, flatter surface suitable for toolbars and inspector rows.</summary>
    Compact,

    /// <summary>Unstyled chrome delegating visual appearance to the caller.</summary>
    Bare
}
