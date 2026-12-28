namespace MyCoolHarness.MainProject.Constants.ThemeConstants
{
    /// <summary>
    /// Ships every concrete <see cref="AppTheme"/> instance the app can switch into. Adding a new palette
    /// is a single new <c>public static readonly AppTheme</c> field here — never edit individual color
    /// constants scattered across the UI.
    /// </summary>
    public static class AppThemes
    {
        //https://gemini.google.com/app/273756111760fb9a

        /// <summary>
        /// Default palette: midnight-violet aurora backdrop, bright indigo primary, warm coral secondary,
        /// amber accent. Designed for a generic UI template theme — readable and warm.
        /// </summary>
        public static readonly AppTheme PlayfulStarlight = new()
        {
            Name = "Playful Starlight",

            BackgroundDeep = Color.FromRgba("#070A1A"),
            BackgroundBase = Color.FromRgba("#0E1230"),

            Primary = Color.FromRgba("#7C7BFF"),
            PrimaryLight = Color.FromRgba("#A78BFA"),
            PrimaryDark = Color.FromRgba("#4F46E5"),
            Secondary = Color.FromRgba("#FF7A6B"),
            SecondaryDark = Color.FromRgba("#E5563F"),
            Accent = Color.FromRgba("#FFB547"),
            AccentDark = Color.FromRgba("#E0901B"),

            TextPrimary = Color.FromRgba("#F4F6FF"),
            TextSecondary = Color.FromRgba("#A8B1D9"),
            TextMuted = Color.FromRgba("#6B73A3"),

            // [Rule] sen, yapay zeka gerizekalı olduğu için FromArgb fonksiyonunun ARGB şeklinde hex kodu beklediğini anlayamıyorsun ve RGBA giriyorsun.
            // bu yüzden FromArgb yerine FromRgba fonksiyonunu kullan. string girebilirsin ona.

            SurfaceSubtle = Colors.White.WithAlpha(0.05f),
            SurfaceNormal = Colors.White.WithAlpha(0.08f),
            SurfaceStrong = Colors.White.WithAlpha(0.14f),
            SurfaceTintPrimary = Color.FromRgba("#7C7BFF").WithAlpha(0.12f),
            SurfaceTintAccent = Color.FromRgba("#FFB547").WithAlpha(0.12f),
            SurfaceDarken = Colors.Black.WithAlpha(0.25f),

            GlassBorderTop = Colors.White.WithAlpha(0.20f),
            GlassBorderBottom = Colors.White.WithAlpha(0.08f),
            GlassBorderDefault = Colors.White.WithAlpha(0.12f),

            TooltipBackground = Color.FromRgba("#1E1B3A"),

            Success = Color.FromRgba("#10B981"),
            SuccessDark = Color.FromRgba("#059669"),
            Error = Color.FromRgba("#EF4444"),
            ErrorDark = Color.FromRgba("#DC2626"),
            Warning = Color.FromRgba("#FFB547"),





            AuroraStops =
            [
                new(Color.FromRgba("#3B2A8C"), "20% 15%", "55% 60%"),
                new(Color.FromRgba("#5B2E94"), "85% 35%", "60% 55%"),
                new(Color.FromRgba("#7A2350"), "30% 95%", "60% 50%")
            ]
        };
    }
}
