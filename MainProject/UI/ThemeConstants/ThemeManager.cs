namespace MyCoolHarness.MainProject.Constants.ThemeConstants
{
    /// <summary>Holds the active <see cref="AppTheme"/> and raises <c>OnThemeChanged</c> through <see cref="Events.MainEvents"/> when swapped.</summary>
    public static class ThemeManager
    {
        const bool IsLogEnabled = true;

        /// <summary>Ordered list of built-in studio themes offered in settings pickers.</summary>
        public static readonly AppTheme[] All = [AppThemes.StudioObsidian, AppThemes.StudioAlabaster];

        /// <summary>Gets the currently active application theme palette.</summary>
        public static AppTheme Current { get; private set; } = AppThemes.StudioObsidian;

        /// <summary>Replaces the active palette and notifies root listeners when the instance changes.</summary>
        /// <param name="theme">Target theme palette to activate.</param>
        public static void Apply(AppTheme theme)
        {
            if (theme == Current) return;
            Current = theme;
            Log($"Theme switched to '{theme.Key}'.", isRun: IsLogEnabled);
            Events.MainEvents.Trigger("OnThemeChanged");
        }

        /// <summary>Resolves and activates a built-in theme by its persisted identifier or display name.</summary>
        /// <param name="themeName">Theme key such as <c>StudioObsidian</c> or <c>StudioAlabaster</c>.</param>
        public static void ApplyByName(string? themeName)
        {
            string normalized = (themeName ?? string.Empty).Trim();
            AppTheme target = normalized switch
            {
                _ when string.Equals(normalized, AppThemes.StudioAlabaster.Key, StringComparison.OrdinalIgnoreCase) => AppThemes.StudioAlabaster,
                _ when string.Equals(normalized, AppThemes.StudioAlabaster.Name, StringComparison.OrdinalIgnoreCase) => AppThemes.StudioAlabaster,
                _ => AppThemes.StudioObsidian
            };
            Apply(target);
        }
    }
}
