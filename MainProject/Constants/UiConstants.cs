namespace MyCoolHarness.MainProject.Constants;

/// <summary>
/// Centralizes UI behavior flags and interaction timing constants.
/// </summary>
public static class UiConstants
{
    /// <summary>Navigation visibility switches shared by root layout components.</summary>
    public static class Navigation
    {
        /// <summary>Controls whether the floating bottom navigation bar is rendered.</summary>
        public const bool ShowBottomNavigation = false;
    }

    /// <summary>Standard UI interaction delays in milliseconds.</summary>
    public static class Delays
    {
        /// <summary>Duration before transient tooltips automatically close.</summary>
        public const int TooltipAutoCloseMs = 3000;

        /// <summary>Minimum display time for splash screens.</summary>
        public const int SplashMinimumMs = 0;

        /// <summary>Duration before transient copied confirmation labels revert to their default text.</summary>
        public const int CopiedFeedbackMs = 1500;
    }
}
