using Microsoft.AspNetCore.Components;
using MyCoolHarness.MainProject.UI.Layout.Architecture;
using MyCoolHarness.MainProject.Constants.ThemeConstants;

namespace MyCoolHarness.MainProject.UI.Elements.Structure
{
    /// <summary>
    /// One-dimensional flexbox container. Sets <c>display:flex</c>, <c>flex-direction</c>,
    /// <c>gap</c>, <c>align-items</c>, <c>justify-content</c> and <c>flex-wrap</c> on a single
    /// inline-styled div so callers never write raw flex CSS at the call site.
    /// </summary>
    public partial class Stack : ThemeComponent
    {
        /// <summary>Child markup rendered inside the flex container.</summary>
        [Parameter] public RenderFragment? ChildContent { get; set; }

        /// <summary>CSS <c>flex-direction</c>. Use values from <see cref="Directions"/>.</summary>
        [Parameter] public string Direction { get; set; } = Directions.Column;

        /// <summary>Gap between children in CSS pixels. Pulls defaults from <see cref="AppMeasures.Space"/>.</summary>
        [Parameter] public int Space { get; set; } = AppMeasures.Space.Medium;

        /// <summary>CSS <c>align-items</c>. Use values from <see cref="Aligns"/>.</summary>
        [Parameter] public string Align { get; set; } = Aligns.Stretch;

        /// <summary>CSS <c>justify-content</c>. Use values from <see cref="Justifies"/>.</summary>
        [Parameter] public string Justify { get; set; } = Justifies.Start;

        /// <summary>Null wraps rows and keeps columns unwrapped; explicit true or false overrides.</summary>
        [Parameter] public bool? Wrap { get; set; }

        /// <summary>CSS pixels added inside the top edge of every direct child.</summary>
        [Parameter] public int ItemPaddingTop { get; set; } = ItemPaddings.Medium;
        /// <summary>CSS pixels added inside the right edge of every direct child.</summary>
        [Parameter] public int ItemPaddingRight { get; set; } = ItemPaddings.Medium;
        /// <summary>CSS pixels added inside the bottom edge of every direct child.</summary>
        [Parameter] public int ItemPaddingBottom { get; set; } = ItemPaddings.Medium;
        /// <summary>CSS pixels added inside the left edge of every direct child.</summary>
        [Parameter] public int ItemPaddingLeft { get; set; } = ItemPaddings.Medium;

        /// <summary>Additional CSS classes appended to the root flex element.</summary>
        [Parameter] public string CustomClass { get; set; } = string.Empty;

        bool EffectiveWrap => Wrap ?? Direction == Directions.Row;

        string _computedStyle =>
            $"display:flex;" +
            $"flex-direction:{Direction};" +
            $"gap:{Space}px;" +
            $"align-items:{Align};" +
            $"justify-content:{Justify};" +
            $"flex-wrap:{(EffectiveWrap ? "wrap" : "nowrap")};" +
            $"--stack-item-pad-top:{ItemPaddingTop}px;" +
            $"--stack-item-pad-right:{ItemPaddingRight}px;" +
            $"--stack-item-pad-bottom:{ItemPaddingBottom}px;" +
            $"--stack-item-pad-left:{ItemPaddingLeft}px;";

        /// <summary>CSS <c>flex-direction</c> token values accepted by <see cref="Direction"/>.</summary>
        public static class Directions
        {
            /// <summary>Horizontal left-to-right flow.</summary>
            public const string Row = "row";
            /// <summary>Vertical top-to-bottom flow.</summary>
            public const string Column = "column";
            /// <summary>Horizontal reversed flow.</summary>
            public const string RowReverse = "row-reverse";
            /// <summary>Vertical reversed flow.</summary>
            public const string ColumnReverse = "column-reverse";
        }

        /// <summary>CSS <c>align-items</c> token values accepted by <see cref="Align"/>.</summary>
        public static class Aligns
        {
            /// <summary>Align children to the cross-axis start edge.</summary>
            public const string Start = "flex-start";
            /// <summary>Center children along the cross axis.</summary>
            public const string Center = "center";
            /// <summary>Align children to the cross-axis end edge.</summary>
            public const string End = "flex-end";
            /// <summary>Stretch children to fill the cross axis.</summary>
            public const string Stretch = "stretch";
            /// <summary>Align children along their text baselines.</summary>
            public const string Baseline = "baseline";
        }

        /// <summary>CSS <c>justify-content</c> token values accepted by <see cref="Justify"/>.</summary>
        public static class Justifies
        {
            /// <summary>Pack children toward the main-axis start.</summary>
            public const string Start = "flex-start";
            /// <summary>Center children along the main axis.</summary>
            public const string Center = "center";
            /// <summary>Pack children toward the main-axis end.</summary>
            public const string End = "flex-end";
            /// <summary>Distribute children with equal space between them.</summary>
            public const string SpaceBetween = "space-between";
            /// <summary>Distribute children with equal space around them.</summary>
            public const string SpaceAround = "space-around";
            /// <summary>Distribute children with identical spacing between all edges.</summary>
            public const string SpaceEvenly = "space-evenly";
        }

        /// <summary>Four named padding tiers (in CSS pixels) for direct children.</summary>
        public static class ItemPaddings
        {
            /// <summary>Zero child padding.</summary>
            public const int None = 0;
            /// <summary>Small child padding tier.</summary>
            public const int Small = AppMeasures.Space.Small;
            /// <summary>Medium child padding tier.</summary>
            public const int Medium = AppMeasures.Space.Medium;
            /// <summary>Large child padding tier.</summary>
            public const int Large = AppMeasures.Space.Large;
        }
    }
}
