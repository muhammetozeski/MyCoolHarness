using System.Globalization;

namespace MyCoolHarness.MainProject.Constants.ThemeConstants
{
    /// <summary>Density levels mapped to surface tokens in <see cref="AppStyles.BuildAcrylicStyle"/>.</summary>
    public enum AcrylicLevel
    {
        /// <summary>Subtle surface tone.</summary>
        Subtle,
        /// <summary>Standard card and panel surface tone.</summary>
        Normal,
        /// <summary>High-contrast raised surface tone for modals and dialogs.</summary>
        Strong,
        /// <summary>Primary-tinted active surface tone.</summary>
        TintPrimary,
        /// <summary>Accent-tinted callout surface tone.</summary>
        TintAccent
    }

    /// <summary>Builds shared CSS declarations for shadows, glows, panel surfaces, and the main window backdrop.</summary>
    public static class AppStyles
    {
        const float BackdropScrimOpacity = 0.45f;
        const float StrongFrostDarkOpacity = 0.90f;
        const float DarkAuroraOpacity = 0.42f;
        const float LightAuroraOpacity = 0.24f;
        const float OpaqueAlphaThreshold = 0.999f;

        /// <summary>Formats a CSS drop or text shadow string from pixel offsets, blur radius, color, and opacity.</summary>
        /// <param name="x">Horizontal offset in pixels.</param>
        /// <param name="y">Vertical offset in pixels.</param>
        /// <param name="blur">Blur radius in pixels.</param>
        /// <param name="color">Base shadow color.</param>
        /// <param name="opacity">Alpha multiplier between 0 and 1.</param>
        /// <returns>CSS shadow declaration value.</returns>
        public static string GetShadow(int x, int y, int blur, Color color, float opacity)
            => $"{x}px {y}px {blur}px rgba({(int)(color.Red * 255)}, {(int)(color.Green * 255)}, {(int)(color.Blue * 255)}, {opacity.ToString(CultureInfo.InvariantCulture)})";

        /// <summary>Subtle elevation shadow.</summary>
        public static string ShadowSoft => GetShadow(0, 4, 12, Colors.Black, 0.14f);

        /// <summary>Medium elevation shadow.</summary>
        public static string ShadowMedium => GetShadow(0, 10, 26, Colors.Black, 0.24f);

        /// <summary>Heavy elevation shadow for floating windows and modal dialogs.</summary>
        public static string ShadowHeavy => GetShadow(0, 20, 44, Colors.Black, 0.36f);

        /// <summary>Primary brand glow shadow.</summary>
        public static string ShadowPrimaryGlow => GetShadow(0, 8, 20, AppColors.Primary, 0.3f);

        /// <summary>Error color glow shadow.</summary>
        public static string ShadowErrorGlow => GetShadow(0, 10, 20, AppColors.Error, 0.35f);

        /// <summary>Builds a tinted glow shadow matching <paramref name="tint"/>.</summary>
        /// <param name="tint">Glow color.</param>
        /// <param name="opacity">Alpha multiplier between 0 and 1.</param>
        /// <returns>CSS box-shadow value.</returns>
        public static string GetGlow(Color tint, float opacity = 0.3f) => GetShadow(0, 8, 20, tint, opacity);

        /// <summary>Builds a black shadow declaration value.</summary>
        /// <param name="x">Horizontal offset in pixels.</param>
        /// <param name="y">Vertical offset in pixels.</param>
        /// <param name="blur">Blur radius in pixels.</param>
        /// <param name="opacity">Alpha multiplier between 0 and 1.</param>
        /// <returns>CSS shadow value.</returns>
        public static string GetShadow(int x, int y, int blur, float opacity) => GetShadow(x, y, blur, Colors.Black, opacity);

        /// <summary>Formats a translucent black scrim color using rgba hex notation.</summary>
        /// <param name="opacity">Alpha multiplier between 0 and 1.</param>
        /// <returns>CSS color literal.</returns>
        public static string Scrim(float opacity) => Colors.Black.WithAlpha(opacity).ToRgbaHex(true);

        /// <summary>Builds the dimming backdrop CSS painted behind modal dialogs when backdrop display is enabled.</summary>
        /// <param name="blur">Backdrop blur radius in pixels.</param>
        /// <returns>CSS declarations for the modal backdrop scrim.</returns>
        public static string BuildBackdropFrost(int blur = AppMeasures.Blur.Light)
            => $"background:{Scrim(BackdropScrimOpacity)};" +
               $"backdrop-filter:blur({blur}px);-webkit-backdrop-filter:blur({blur}px);";

        /// <summary>
        /// Builds panel surface CSS from the active theme. Opaque studio tokens emit solid backgrounds so
        /// clickable surfaces retain alpha 255 for frameless hit testing.
        /// </summary>
        /// <param name="level">Target surface elevation tone.</param>
        /// <param name="blur">Blur radius applied only when the resolved surface token is translucent.</param>
        /// <returns>CSS declaration block for background, border, and shadow.</returns>
        public static string BuildAcrylicStyle(AcrylicLevel level = AcrylicLevel.Normal, int blur = AppMeasures.Blur.Normal)
        {
            Color bg = level switch
            {
                AcrylicLevel.Subtle => AppColors.SurfaceSubtle,
                AcrylicLevel.Strong => AppColors.SurfaceStrong,
                AcrylicLevel.TintPrimary => AppColors.SurfaceTintPrimary,
                AcrylicLevel.TintAccent => AppColors.SurfaceTintAccent,
                _ => AppColors.SurfaceNormal
            };

            string borderAndShadow =
                $"border:1px solid {AppColors.GlassBorderDefault.ToRgbaHex(true)};" +
                $"box-shadow:inset 0 1px 0 {AppColors.GlassBorderTop.ToRgbaHex(true)}," +
                $"inset 0 -1px 0 {AppColors.GlassBorderBottom.ToRgbaHex(true)},{ShadowSoft};";

            if (bg.Alpha >= OpaqueAlphaThreshold)
            {
                return $"background:{bg.ToRgbaHex(true)};{borderAndShadow}";
            }

            string background = level == AcrylicLevel.Strong
                ? $"linear-gradient({bg.ToRgbaHex(true)}, {bg.ToRgbaHex(true)}), " +
                  $"linear-gradient({AppColors.BackgroundDeep.WithAlpha(StrongFrostDarkOpacity).ToRgbaHex(true)}, {AppColors.BackgroundDeep.WithAlpha(StrongFrostDarkOpacity).ToRgbaHex(true)})"
                : bg.ToRgbaHex(true);

            return $"background:{background};" +
                   $"backdrop-filter:blur({blur}px) saturate(140%);-webkit-backdrop-filter:blur({blur}px) saturate(140%);" +
                   borderAndShadow;
        }

        /// <summary>Builds CSS for edge-pinned header and footer bars using the active theme surface.</summary>
        /// <param name="pinnedToBottom">True to round top corners and keep only the top edge border; false for bottom.</param>
        /// <returns>CSS declaration block for the bar surface.</returns>
        public static string BuildBarSurface(bool pinnedToBottom)
        {
            string innerEdge = pinnedToBottom
                ? $"border-top-left-radius:{AppMeasures.Radius.XLarge}px;border-top-right-radius:{AppMeasures.Radius.XLarge}px;border-bottom:none;"
                : $"border-bottom-left-radius:{AppMeasures.Radius.XLarge}px;border-bottom-right-radius:{AppMeasures.Radius.XLarge}px;border-top:none;";
            return BuildAcrylicStyle(AcrylicLevel.Subtle, AppMeasures.Blur.Strong) + innerEdge + "border-left:none;border-right:none;";
        }

        /// <summary>Builds the opaque main-window gradient backdrop layered with subtle radial stops from the active theme.</summary>
        /// <returns>CSS background declaration string.</returns>
        public static string BuildAuroraBackground()
        {
            float bloomOpacity = ThemeManager.Current.IsDark ? DarkAuroraOpacity : LightAuroraOpacity;
            string radials = string.Join(", ", AppColors.AuroraStops.Select(stop =>
                $"radial-gradient(ellipse {stop.Size} at {stop.Position}, {stop.Color.WithAlpha(bloomOpacity).ToRgbaHex(true)} 0%, transparent 70%)"));
            return $"background:{radials}, linear-gradient(180deg, {AppColors.BackgroundBase.ToRgbaHex(true)} 0%, {AppColors.BackgroundDeep.ToRgbaHex(true)} 100%);";
        }
    }
}
