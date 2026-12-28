namespace MyCoolHarness.MainProject.Constants.ThemeConstants
{
    /// <summary>
    /// Centralized numeric scale for spacing, sizing, typography, radii, opacity, blur, z-order, and animation timing.
    /// </summary>
    public static class AppMeasures
    {
        /// <summary>Geometry and timing defaults for floating tooltips and popovers.</summary>
        public static class Tooltip
        {
            /// <summary>Default maximum width in CSS px for text tooltips.</summary>
            public const int TextWidth = 260;
            /// <summary>Maximum width in CSS px for wide tabular tooltips.</summary>
            public const int TableWidth = 500;
            /// <summary>Maximum height in CSS px for compact text tooltips.</summary>
            public const int TextHeight = 180;
            /// <summary>Maximum height in CSS px for expanded scrollable tooltips.</summary>
            public const int MaximumHeight = 320;
            /// <summary>Minimum clearance in CSS px between a tooltip and viewport edges.</summary>
            public const int ViewportInset = 24;
            /// <summary>Default column width in CSS px for tabular tooltip layouts.</summary>
            public const int ColumnWidth = 130;
            /// <summary>Hover delay in milliseconds before a tooltip opens.</summary>
            public const int OpenDelay = 1000;
            /// <summary>Grace delay in milliseconds before a tooltip closes on pointer exit.</summary>
            public const int CloseDelay = 120;
            /// <summary>Fade-in duration in milliseconds for opened tooltips.</summary>
            public const int FadeDuration = 600;
        }

        /// <summary>Corner radii in CSS px (Circular and Pill are special tokens).</summary>
        public static class Radius
        {
            /// <summary>2 px corner radius.</summary>
            public const int Px2 = 2;
            /// <summary>4 px corner radius.</summary>
            public const int Px4 = 4;
            /// <summary>6 px corner radius.</summary>
            public const int Px6 = 6;
            /// <summary>16 px corner radius.</summary>
            public const int Px16 = 16;
            /// <summary>32 px corner radius.</summary>
            public const int Px32 = 32;
            /// <summary>Small 8 px corner radius.</summary>
            public const int Small = 8;
            /// <summary>Medium 12 px corner radius.</summary>
            public const int Medium = 12;
            /// <summary>Large 20 px corner radius.</summary>
            public const int Large = 20;
            /// <summary>Extra-large 24 px corner radius.</summary>
            public const int XLarge = 24;
            /// <summary>50% radius used to turn a square container into a circle.</summary>
            public const int Circular = 50;
            /// <summary>9999 px radius used to form a pill/stadium silhouette.</summary>
            public const int Pill = 9999;
        }

        /// <summary>Backdrop-filter blur strengths in CSS px for acrylic surfaces.</summary>
        public static class Blur
        {
            /// <summary>4 px light backdrop blur.</summary>
            public const int Light = 4;
            /// <summary>8 px subtle backdrop blur.</summary>
            public const int Subtle = 8;
            /// <summary>16 px standard backdrop blur.</summary>
            public const int Normal = 16;
            /// <summary>24 px strong backdrop blur.</summary>
            public const int Strong = 24;
            /// <summary>32 px heavy backdrop blur.</summary>
            public const int Heavy = 32;
        }

        /// <summary>Spacing ladder in CSS px for padding, margins, gaps, and offsets.</summary>
        public static class Space
        {
            /// <summary>2 px spacing step.</summary>
            public const int Px2 = 2;
            /// <summary>4 px spacing step.</summary>
            public const int Px4 = 4;
            /// <summary>6 px spacing step.</summary>
            public const int Px6 = 6;
            /// <summary>8 px spacing step.</summary>
            public const int Px8 = 8;
            /// <summary>10 px spacing step.</summary>
            public const int Px10 = 10;
            /// <summary>12 px spacing step.</summary>
            public const int Px12 = 12;
            /// <summary>14 px spacing step.</summary>
            public const int Px14 = 14;
            /// <summary>16 px spacing step.</summary>
            public const int Px16 = 16;
            /// <summary>20 px spacing step.</summary>
            public const int Px20 = 20;
            /// <summary>24 px spacing step.</summary>
            public const int Px24 = 24;
            /// <summary>28 px spacing step.</summary>
            public const int Px28 = 28;
            /// <summary>32 px spacing step.</summary>
            public const int Px32 = 32;
            /// <summary>40 px spacing step.</summary>
            public const int Px40 = 40;
            /// <summary>50 px spacing step.</summary>
            public const int Px50 = 50;
            /// <summary>60 px spacing step.</summary>
            public const int Px60 = 60;
            /// <summary>80 px spacing step.</summary>
            public const int Px80 = 80;
            /// <summary>90 px spacing step.</summary>
            public const int Px90 = 90;
            /// <summary>100 px spacing step.</summary>
            public const int Px100 = 100;
            /// <summary>120 px spacing step.</summary>
            public const int Px120 = 120;
            /// <summary>150 px spacing step.</summary>
            public const int Px150 = 150;
            /// <summary>Extra-small spacing alias (4 px).</summary>
            public const int XSmall = Px4;
            /// <summary>Small spacing alias (8 px).</summary>
            public const int Small = Px8;
            /// <summary>Medium spacing alias (16 px).</summary>
            public const int Medium = Px16;
            /// <summary>Large spacing alias (24 px).</summary>
            public const int Large = Px24;
            /// <summary>Extra-large spacing alias (32 px).</summary>
            public const int XLarge = Px32;
            /// <summary>Top inset pushing page headers below status bars.</summary>
            public const int ScreenTopInset = 50;
            /// <summary>Bottom scroll inset matching the floating navigation bar height.</summary>
            public const int ScrollBottomInset = Size.BottomNavHeight;
        }

        /// <summary>Exact element dimension steps in CSS px.</summary>
        public static class Size
        {
            /// <summary>1 px dimension step.</summary>
            public const int Px1 = 1;
            /// <summary>4 px dimension step.</summary>
            public const int Px4 = 4;
            /// <summary>5 px dimension step.</summary>
            public const int Px5 = 5;
            /// <summary>12 px dimension step.</summary>
            public const int Px12 = 12;
            /// <summary>14 px dimension step.</summary>
            public const int Px14 = 14;
            /// <summary>16 px dimension step.</summary>
            public const int Px16 = 16;
            /// <summary>20 px dimension step.</summary>
            public const int Px20 = 20;
            /// <summary>22 px dimension step.</summary>
            public const int Px22 = 22;
            /// <summary>24 px dimension step.</summary>
            public const int Px24 = 24;
            /// <summary>28 px dimension step.</summary>
            public const int Px28 = 28;
            /// <summary>32 px dimension step.</summary>
            public const int Px32 = 32;
            /// <summary>36 px dimension step.</summary>
            public const int Px36 = 36;
            /// <summary>40 px dimension step.</summary>
            public const int Px40 = 40;
            /// <summary>44 px dimension step.</summary>
            public const int Px44 = 44;
            /// <summary>48 px dimension step.</summary>
            public const int Px48 = 48;
            /// <summary>50 px dimension step.</summary>
            public const int Px50 = 50;
            /// <summary>60 px dimension step.</summary>
            public const int Px60 = 60;
            /// <summary>64 px dimension step.</summary>
            public const int Px64 = 64;
            /// <summary>70 px dimension step.</summary>
            public const int Px70 = 70;
            /// <summary>80 px dimension step.</summary>
            public const int Px80 = 80;
            /// <summary>100 px dimension step.</summary>
            public const int Px100 = 100;
            /// <summary>110 px dimension step.</summary>
            public const int Px110 = 110;
            /// <summary>120 px dimension step.</summary>
            public const int Px120 = 120;
            /// <summary>140 px dimension step.</summary>
            public const int Px140 = 140;
            /// <summary>180 px dimension step.</summary>
            public const int Px180 = 180;
            /// <summary>200 px dimension step.</summary>
            public const int Px200 = 200;
            /// <summary>220 px dimension step.</summary>
            public const int Px220 = 220;
            /// <summary>260 px dimension step.</summary>
            public const int Px260 = 260;
            /// <summary>280 px dimension step.</summary>
            public const int Px280 = 280;
            /// <summary>300 px dimension step.</summary>
            public const int Px300 = 300;
            /// <summary>320 px dimension step.</summary>
            public const int Px320 = 320;
            /// <summary>360 px dimension step.</summary>
            public const int Px360 = 360;
            /// <summary>400 px dimension step.</summary>
            public const int Px400 = 400;
            /// <summary>420 px dimension step.</summary>
            public const int Px420 = 420;
            /// <summary>680 px dimension step.</summary>
            public const int Px680 = 680;
            /// <summary>Height of the floating bottom navigation bar in CSS px.</summary>
            public const int BottomNavHeight = 70;
            /// <summary>Minimum width in CSS px for resizable desktop windows and modals.</summary>
            public const int MinWindowWidth = 320;
            /// <summary>Minimum height in CSS px for resizable desktop windows and modals.</summary>
            public const int MinWindowHeight = 200;
            /// <summary>Default width in CSS px for studio modals.</summary>
            public const int ModalDefaultWidth = 760;
            /// <summary>Default height in CSS px for studio modals.</summary>
            public const int ModalDefaultHeight = 560;
            /// <summary>Edge hit-zone thickness in CSS px for 8-way window resize handles.</summary>
            public const int ResizeHandlePx = 6;
        }

        /// <summary>Unitless percentage tokens; append '%' at CSS call sites.</summary>
        public static class Percent
        {
            /// <summary>50 percent.</summary>
            public const int Half = 50;
            /// <summary>88 percent.</summary>
            public const int Most = 88;
            /// <summary>100 percent.</summary>
            public const int Full = 100;
            /// <summary>200 percent.</summary>
            public const int Double = 200;
        }

        /// <summary>Viewport height tokens; append 'vh' at CSS call sites.</summary>
        public static class Viewport
        {
            /// <summary>80 vh.</summary>
            public const int Most = 80;
            /// <summary>100 vh.</summary>
            public const int Full = 100;
            /// <summary>110 vh.</summary>
            public const int Overflow = 110;
        }

        /// <summary>Border and outline thickness values in CSS px.</summary>
        public static class Border
        {
            /// <summary>1 px hairline border.</summary>
            public const int Thin = 1;
            /// <summary>2 px medium border.</summary>
            public const int Medium = 2;
            /// <summary>3 px thick border.</summary>
            public const int Thick = 3;
            /// <summary>6 px heavy border.</summary>
            public const int Heavy = 6;
        }

        /// <summary>Invariant CSS letter-spacing tokens in px.</summary>
        public static class Tracking
        {
            /// <summary>0.5 px normal tracking.</summary>
            public const string Normal = "0.5";
            /// <summary>0.8 px wide tracking.</summary>
            public const string Wide = "0.8";
            /// <summary>1.5 px widest tracking.</summary>
            public const string Widest = "1.5";
        }

        /// <summary>Font sizes in CSS px and shared system font stack.</summary>
        public static class Font
        {
            /// <summary>Default UI font stack shared across root styles and floating tooltips.</summary>
            public const string SystemStack = "\"Noto Color Emoji\", -apple-system, BlinkMacSystemFont, \"Segoe UI\", Roboto, Helvetica, Arial, sans-serif";
            /// <summary>Monospace font stack used for code blocks, terminal logs, and diff output.</summary>
            public const string MonoStack = "\"Cascadia Code\", \"JetBrains Mono\", Consolas, \"Courier New\", \"Noto Color Emoji\", monospace";
            /// <summary>10 px extra-small font size.</summary>
            public const int XSmall = 10;
            /// <summary>12 px small font size.</summary>
            public const int Small = 12;
            /// <summary>14 px normal body font size.</summary>
            public const int Normal = 14;
            /// <summary>16 px medium font size.</summary>
            public const int Medium = 16;
            /// <summary>20 px large font size.</summary>
            public const int Large = 20;
            /// <summary>24 px section title font size.</summary>
            public const int Title = 24;
            /// <summary>32 px hero font size.</summary>
            public const int Hero = 32;
            /// <summary>36 px headline font size.</summary>
            public const int Headline = 36;
            /// <summary>40 px display font size.</summary>
            public const int Display = 40;
            /// <summary>48 px giant font size.</summary>
            public const int Giant = 48;
            /// <summary>64 px mega font size.</summary>
            public const int Mega = 64;
        }

        /// <summary>CSS font-weight scale values.</summary>
        public static class Weight
        {
            /// <summary>300 light weight.</summary>
            public const int Light = 300;
            /// <summary>400 regular weight.</summary>
            public const int Normal = 400;
            /// <summary>500 medium-light weight.</summary>
            public const int Semibold = 500;
            /// <summary>600 semi-bold weight.</summary>
            public const int Medium = 600;
            /// <summary>700 bold weight.</summary>
            public const int Heavy = 700;
            /// <summary>800 extra-bold weight.</summary>
            public const int Bold = 800;
            /// <summary>900 black weight.</summary>
            public const int Black = 900;
        }

        /// <summary>Unitless CSS line-height multipliers.</summary>
        public static class LineHeight
        {
            /// <summary>1.0 single line height.</summary>
            public const string None = "1";
            /// <summary>1.2 tight line height.</summary>
            public const string Tight = "1.2";
            /// <summary>1.4 snug line height.</summary>
            public const string Snug = "1.4";
            /// <summary>1.5 standard readable line height.</summary>
            public const string Normal = "1.5";
            /// <summary>1.7 relaxed line height.</summary>
            public const string Relaxed = "1.7";
        }

        /// <summary>Invariant CSS opacity levels (0 to 1).</summary>
        public static class Opacity
        {
            /// <summary>0.5 disabled state opacity.</summary>
            public const string Disabled = "0.5";
            /// <summary>0.6 dim state opacity.</summary>
            public const string Dim = "0.6";
            /// <summary>0.7 muted state opacity.</summary>
            public const string Muted = "0.7";
            /// <summary>0.8 soft state opacity.</summary>
            public const string Soft = "0.8";
            /// <summary>0.9 high-visibility opacity.</summary>
            public const string Bright = "0.9";
        }

        /// <summary>Ordered CSS z-index layering levels.</summary>
        public static class ZLayer
        {
            /// <summary>Base content layer (1).</summary>
            public const int Base = 1;
            /// <summary>Raised card layer (2).</summary>
            public const int Raised = 2;
            /// <summary>Floating control layer (5).</summary>
            public const int Float = 5;
            /// <summary>Dropdown menu layer (10).</summary>
            public const int Dropdown = 10;
            /// <summary>Sticky header/footer layer (50).</summary>
            public const int Sticky = 50;
            /// <summary>Overlay layer below floating windows (100).</summary>
            public const int Overlay = 100;
            /// <summary>Maximum z-index reserved for base desktop windows (899).</summary>
            public const int BaseWindowMax = 899;
            /// <summary>Transient popover layer sitting above base windows and below modals (950).</summary>
            public const int PagePopover = 950;
            /// <summary>Starting z-index for modal dialogs and modal desktop windows (1000).</summary>
            public const int ModalBase = 1000;
            /// <summary>Modal dialog layer alias matching <see cref="ModalBase"/> (1000).</summary>
            public const int Modal = ModalBase;
            /// <summary>Popover and dropdown layer above modal dialogs (1500).</summary>
            public const int ModalPopover = 1500;
            /// <summary>Popover and tooltip layer alias matching <see cref="ModalPopover"/> (1500).</summary>
            public const int Popover = ModalPopover;
            /// <summary>Toast notification layer (2000).</summary>
            public const int Toast = 2000;
            /// <summary>Topmost visual effects layer (2500).</summary>
            public const int Effect = 2500;
        }

        /// <summary>Transition and animation durations in seconds; append 's' at call sites.</summary>
        public static class Duration
        {
            /// <summary>0.15 s instant transition.</summary>
            public const string Instant = "0.15";
            /// <summary>0.2 s fast transition.</summary>
            public const string Fast = "0.2";
            /// <summary>0.3 s standard transition.</summary>
            public const string Normal = "0.3";
            /// <summary>0.4 s medium transition.</summary>
            public const string Medium = "0.4";
            /// <summary>0.6 s slow transition.</summary>
            public const string Slow = "0.6";
            /// <summary>0.8 s slower transition.</summary>
            public const string Slower = "0.8";
            /// <summary>1 s long animation duration.</summary>
            public const string Long = "1";
            /// <summary>1.5 s extended animation duration.</summary>
            public const string Longer = "1.5";
            /// <summary>2 s very slow animation duration.</summary>
            public const string VerySlow = "2";
            /// <summary>3 s slowest ambient animation duration.</summary>
            public const string Slowest = "3";
        }

        /// <summary>Dimensions and cadence for the shared loading spinner.</summary>
        public static class Spinner
        {
            /// <summary>Outer diameter of the spinner in CSS px.</summary>
            public const int SizePx = 44;
            /// <summary>Stroke thickness of the spinner ring in CSS px.</summary>
            public const int BorderWidthPx = 4;
            /// <summary>Full rotation duration in milliseconds.</summary>
            public const int SpinDurationMs = 1000;
        }
    }
}
