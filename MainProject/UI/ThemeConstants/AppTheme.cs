namespace MyCoolHarness.MainProject.Constants.ThemeConstants
{
    /// <summary>
    /// Immutable design palette read through <see cref="AppColors"/> and swapped via <see cref="ThemeManager.Apply"/>.
    /// </summary>
    public sealed record AppTheme
    {
        /// <summary>Stable theme identifier persisted in settings (for example <c>StudioObsidian</c>).</summary>
        public required string Key { get; init; }

        /// <summary>Human-readable palette name shown in settings pickers.</summary>
        public required string Name { get; init; }

        /// <summary>Indicates whether the theme uses a dark background luminance.</summary>
        public bool IsDark { get; init; } = true;

        /// <summary>Optional compact control background surface color.</summary>
        public Color? Control { get; init; }

        /// <summary>Optional compact control hover surface color.</summary>
        public Color? ControlHover { get; init; }

        /// <summary>Optional compact control border stroke color.</summary>
        public Color? ControlBorder { get; init; }

        /// <summary>Deepest page backdrop color beneath gradients and panels.</summary>
        public required Color BackgroundDeep { get; init; }

        /// <summary>Lifted page backdrop tone paired with <see cref="BackgroundDeep"/>.</summary>
        public required Color BackgroundBase { get; init; }

        /// <summary>Primary brand fill color for active controls, indicators, and focus rings.</summary>
        public required Color Primary { get; init; }

        /// <summary>Brighter primary stop used for highlights and dark-surface links.</summary>
        public required Color PrimaryLight { get; init; }

        /// <summary>Deep primary stop used for gradient endpoints and active fills.</summary>
        public required Color PrimaryDark { get; init; }

        /// <summary>Secondary brand accent paired with <see cref="Primary"/>.</summary>
        public required Color Secondary { get; init; }

        /// <summary>Darker companion color for <see cref="Secondary"/>.</summary>
        public required Color SecondaryDark { get; init; }

        /// <summary>High-visibility accent hue for emphasis badges and primary gradients.</summary>
        public required Color Accent { get; init; }

        /// <summary>Darker companion color for <see cref="Accent"/>.</summary>
        public required Color AccentDark { get; init; }

        /// <summary>Primary body text color over regular surfaces.</summary>
        public required Color TextPrimary { get; init; }

        /// <summary>Secondary text color for captions, metadata, and subtitles.</summary>
        public required Color TextSecondary { get; init; }

        /// <summary>Muted text color for placeholders and low-emphasis labels.</summary>
        public required Color TextMuted { get; init; }

        /// <summary>Subtle opaque surface used for quiet rows, sidebars, and input wells.</summary>
        public required Color SurfaceSubtle { get; init; }

        /// <summary>Standard card and panel surface fill.</summary>
        public required Color SurfaceNormal { get; init; }

        /// <summary>Strong surface fill for headers, dialogs, and raised chrome.</summary>
        public required Color SurfaceStrong { get; init; }

        /// <summary>Elevated opaque surface for floating panes and nested modal cards.</summary>
        public Color? SurfaceElevated { get; init; }

        /// <summary>Opaque code, terminal, and monospace diff canvas background.</summary>
        public Color? SurfaceCode { get; init; }

        /// <summary>Primary-tinted surface for selected items and active message accents.</summary>
        public required Color SurfaceTintPrimary { get; init; }

        /// <summary>Accent-tinted surface for highlighted callouts and thinking blocks.</summary>
        public required Color SurfaceTintAccent { get; init; }

        /// <summary>Deep shaded opaque surface used for recessed chrome and secondary buttons.</summary>
        public required Color SurfaceDarken { get; init; }

        /// <summary>Upper edge border highlight color.</summary>
        public required Color GlassBorderTop { get; init; }

        /// <summary>Lower edge border shadow color.</summary>
        public required Color GlassBorderBottom { get; init; }

        /// <summary>Standard 1 px border stroke color.</summary>
        public required Color GlassBorderDefault { get; init; }

        /// <summary>Opaque fill for tooltips and anchored popovers.</summary>
        public required Color TooltipBackground { get; init; }

        /// <summary>Positive status color for success states and completed tools.</summary>
        public required Color Success { get; init; }

        /// <summary>Darker companion color for <see cref="Success"/>.</summary>
        public required Color SuccessDark { get; init; }

        /// <summary>Destructive and error status color.</summary>
        public required Color Error { get; init; }

        /// <summary>Darker companion color for <see cref="Error"/>.</summary>
        public required Color ErrorDark { get; init; }

        /// <summary>Caution and pending-approval amber status color.</summary>
        public required Color Warning { get; init; }

        /// <summary>Background fill for added lines in unified diff viewers.</summary>
        public Color? DiffAddedBackground { get; init; }

        /// <summary>Foreground text color for added lines in unified diff viewers.</summary>
        public Color? DiffAddedText { get; init; }

        /// <summary>Background fill for removed lines in unified diff viewers.</summary>
        public Color? DiffRemovedBackground { get; init; }

        /// <summary>Foreground text color for removed lines in unified diff viewers.</summary>
        public Color? DiffRemovedText { get; init; }

        /// <summary>Background fill for hunk header lines in unified diff viewers.</summary>
        public Color? DiffHunkBackground { get; init; }

        /// <summary>Foreground text color for hunk header lines in unified diff viewers.</summary>
        public Color? DiffHunkText { get; init; }

        /// <summary>Optional override for inline hyperlink text drawn on regular surfaces.</summary>
        public Color? TextLinkOverride { get; init; }

        /// <summary>Optional override for text drawn on warning-filled surfaces.</summary>
        public Color? TextOnWarningOverride { get; init; }

        /// <summary>Optional named surface gradient pairs for themed panels.</summary>
        public (Color Start, Color End)[] SurfaceGradients { get; init; } = [];

        /// <summary>Radial gradient stops rendered over the main window backdrop.</summary>
        public required AuroraStop[] AuroraStops { get; init; }

        /// <summary>Default foreground text color painted on saturated brand or status fills.</summary>
        public Color TextOnFilledSurface { get; init; } = Colors.White;

        /// <summary>Text color painted on primary and accent gradient fills.</summary>
        public Color TextOnAccent => TextOnFilledSurface;

        /// <summary>Text color painted on error and danger fills.</summary>
        public Color TextOnDanger => TextOnFilledSurface;

        /// <summary>Text color painted on success fills.</summary>
        public Color TextOnSuccess => TextOnFilledSurface;

        /// <summary>Text color painted on warning fills.</summary>
        public Color TextOnWarning => TextOnWarningOverride ?? TextOnFilledSurface;

        /// <summary>Clickable inline-link color drawn on regular surfaces.</summary>
        public Color TextLink => TextLinkOverride ?? Primary;

        /// <summary>Inline error message text color on regular surfaces.</summary>
        public Color TextDanger => Error;

        /// <summary>Inline success message text color on regular surfaces.</summary>
        public Color TextSuccess => Success;

        /// <summary>Inline warning message text color on regular surfaces.</summary>
        public Color TextWarning => Warning;

        /// <summary>Emoji tint matching <see cref="TextOnAccent"/>.</summary>
        public Color EmojiOnAccent => TextOnAccent;

        /// <summary>Emoji tint matching <see cref="TextOnDanger"/>.</summary>
        public Color EmojiOnDanger => TextOnDanger;

        /// <summary>Emoji tint matching <see cref="TextOnSuccess"/>.</summary>
        public Color EmojiOnSuccess => TextOnSuccess;

        /// <summary>Emoji tint matching <see cref="TextOnWarning"/>.</summary>
        public Color EmojiOnWarning => TextOnWarning;

        /// <summary>Decorative emoji tinted with <see cref="Accent"/>.</summary>
        public Color EmojiAccent => Accent;

        /// <summary>Decorative emoji tinted with <see cref="Primary"/>.</summary>
        public Color EmojiPrimary => Primary;

        /// <summary>Decorative emoji tinted with <see cref="Warning"/>.</summary>
        public Color EmojiWarning => Warning;

        /// <summary>Decorative emoji tinted with <see cref="Success"/>.</summary>
        public Color EmojiSuccess => Success;

        /// <summary>Decorative emoji tinted with <see cref="Error"/>.</summary>
        public Color EmojiDanger => Error;

        /// <summary>Alias for <see cref="SurfaceNormal"/>.</summary>
        public Color Surface => SurfaceNormal;

        /// <summary>Alias for <see cref="SurfaceDarken"/>.</summary>
        public Color SurfaceDark => SurfaceDarken;

        /// <summary>Alias for <see cref="BackgroundDeep"/>.</summary>
        public Color Background => BackgroundDeep;
    }

    /// <summary>Single radial-gradient stop painted over the main window backdrop.</summary>
    /// <param name="Color">Tint color of the radial bloom.</param>
    /// <param name="Position">CSS background-position expression.</param>
    /// <param name="Size">CSS ellipse size expression.</param>
    public sealed record AuroraStop(Color Color, string Position, string Size);
}
