namespace MyCoolHarness.MainProject.Constants.ThemeConstants
{
    /// <summary>
    /// Concrete studio palettes available in the application. Every interactive surface color is fully opaque (alpha 255).
    /// </summary>
    public static class AppThemes
    {
        // [Rule] sen, yapay zeka gerizekalı olduğu için FromArgb fonksiyonunun ARGB şeklinde hex kodu beklediğini anlayamıyorsun ve RGBA giriyorsun.
        // bu yüzden FromArgb yerine FromRgba fonksiyonunu kullan. string girebilirsin ona.

        /// <summary>Default dark studio palette: deep obsidian/slate surfaces, bright cyan/indigo accents, and readable code/diff tones.</summary>
        public static readonly AppTheme StudioObsidian = new()
        {
            Key = "StudioObsidian",
            Name = "Studio Obsidian",
            IsDark = true,

            BackgroundDeep = Color.FromRgba("#090D16"),
            BackgroundBase = Color.FromRgba("#0F1623"),

            Primary = Color.FromRgba("#0891B2"),
            PrimaryLight = Color.FromRgba("#22D3EE"),
            PrimaryDark = Color.FromRgba("#4338CA"),
            Secondary = Color.FromRgba("#6366F1"),
            SecondaryDark = Color.FromRgba("#4338CA"),
            Accent = Color.FromRgba("#4F46E5"),
            AccentDark = Color.FromRgba("#3730A3"),

            TextPrimary = Color.FromRgba("#F1F5F9"),
            TextSecondary = Color.FromRgba("#B6C3D6"),
            TextMuted = Color.FromRgba("#8294B0"),
            TextLinkOverride = Color.FromRgba("#22D3EE"),
            TextOnWarningOverride = Color.FromRgba("#111827"),

            SurfaceSubtle = Color.FromRgba("#131B2B"),
            SurfaceNormal = Color.FromRgba("#172133"),
            SurfaceStrong = Color.FromRgba("#1E2A40"),
            SurfaceElevated = Color.FromRgba("#24324B"),
            SurfaceCode = Color.FromRgba("#0B111C"),
            SurfaceTintPrimary = Color.FromRgba("#102B3B"),
            SurfaceTintAccent = Color.FromRgba("#1D2345"),
            SurfaceDarken = Color.FromRgba("#0C121E"),

            Control = Color.FromRgba("#1C273B"),
            ControlHover = Color.FromRgba("#26354F"),
            ControlBorder = Color.FromRgba("#344766"),

            GlassBorderTop = Color.FromRgba("#3F5475"),
            GlassBorderBottom = Color.FromRgba("#1B2638"),
            GlassBorderDefault = Color.FromRgba("#2B3B55"),

            TooltipBackground = Color.FromRgba("#1A2538"),

            Success = Color.FromRgba("#10B981"),
            SuccessDark = Color.FromRgba("#047857"),
            Error = Color.FromRgba("#F43F5E"),
            ErrorDark = Color.FromRgba("#BE123C"),
            Warning = Color.FromRgba("#F59E0B"),

            DiffAddedBackground = Color.FromRgba("#0D2B24"),
            DiffAddedText = Color.FromRgba("#6EE7B7"),
            DiffRemovedBackground = Color.FromRgba("#33131E"),
            DiffRemovedText = Color.FromRgba("#FDA4AF"),
            DiffHunkBackground = Color.FromRgba("#13253D"),
            DiffHunkText = Color.FromRgba("#7DD3FC"),

            AuroraStops =
            [
                new(Color.FromRgba("#0E4A63"), "16% 12%", "52% 48%"),
                new(Color.FromRgba("#282B6B"), "84% 20%", "54% 52%"),
                new(Color.FromRgba("#0D3B3E"), "38% 92%", "56% 48%")
            ]
        };

        /// <summary>High-contrast light studio palette: crisp off-white surfaces, dark ink text, royal blue accents, and sharp borders.</summary>
        public static readonly AppTheme StudioAlabaster = new()
        {
            Key = "StudioAlabaster",
            Name = "Studio Alabaster",
            IsDark = false,

            BackgroundDeep = Color.FromRgba("#E6ECF4"),
            BackgroundBase = Color.FromRgba("#F4F7FB"),

            Primary = Color.FromRgba("#1D4ED8"),
            PrimaryLight = Color.FromRgba("#2563EB"),
            PrimaryDark = Color.FromRgba("#1E40AF"),
            Secondary = Color.FromRgba("#0284C7"),
            SecondaryDark = Color.FromRgba("#0369A1"),
            Accent = Color.FromRgba("#4338CA"),
            AccentDark = Color.FromRgba("#312E81"),

            TextPrimary = Color.FromRgba("#0F172A"),
            TextSecondary = Color.FromRgba("#334155"),
            TextMuted = Color.FromRgba("#5B6B82"),
            TextLinkOverride = Color.FromRgba("#1D4ED8"),
            TextOnWarningOverride = Color.FromRgba("#0F172A"),

            SurfaceSubtle = Color.FromRgba("#F8FAFC"),
            SurfaceNormal = Color.FromRgba("#FFFFFF"),
            SurfaceStrong = Color.FromRgba("#EEF2F7"),
            SurfaceElevated = Color.FromRgba("#FFFFFF"),
            SurfaceCode = Color.FromRgba("#F1F5F9"),
            SurfaceTintPrimary = Color.FromRgba("#DCEBFF"),
            SurfaceTintAccent = Color.FromRgba("#E4E7FF"),
            SurfaceDarken = Color.FromRgba("#DCE4EE"),

            Control = Color.FromRgba("#FFFFFF"),
            ControlHover = Color.FromRgba("#E9F0F8"),
            ControlBorder = Color.FromRgba("#AEBDD1"),

            GlassBorderTop = Color.FromRgba("#FFFFFF"),
            GlassBorderBottom = Color.FromRgba("#BAC7D8"),
            GlassBorderDefault = Color.FromRgba("#C2CFE0"),

            TooltipBackground = Color.FromRgba("#FFFFFF"),

            Success = Color.FromRgba("#059669"),
            SuccessDark = Color.FromRgba("#047857"),
            Error = Color.FromRgba("#E11D48"),
            ErrorDark = Color.FromRgba("#BE123C"),
            Warning = Color.FromRgba("#D97706"),

            DiffAddedBackground = Color.FromRgba("#DCFCE7"),
            DiffAddedText = Color.FromRgba("#065F46"),
            DiffRemovedBackground = Color.FromRgba("#FFE4E6"),
            DiffRemovedText = Color.FromRgba("#9F1239"),
            DiffHunkBackground = Color.FromRgba("#DBEAFE"),
            DiffHunkText = Color.FromRgba("#1E40AF"),

            AuroraStops =
            [
                new(Color.FromRgba("#BFDBFE"), "18% 10%", "50% 45%"),
                new(Color.FromRgba("#C7D2FE"), "86% 24%", "48% 50%"),
                new(Color.FromRgba("#BAE6FD"), "42% 94%", "52% 45%")
            ]
        };
    }
}
