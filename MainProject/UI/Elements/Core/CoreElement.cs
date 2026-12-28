using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using MyCoolHarness.MainProject.UI.Layout.Architecture;

namespace MyCoolHarness.MainProject.UI.Elements.Core;

/// <summary>Gives controls with one designated native element shared geometry, positioning, and focus APIs.</summary>
public class CoreElement : ThemeComponent, IAsyncDisposable
{
    /// <summary>Injected Blazor JavaScript interop runtime used to bind native DOM elements.</summary>
    [Inject] protected IJSRuntime? ElementJavaScript { get; set; }

    /// <summary>Reference to the primary native HTML element rendered by this control.</summary>
    protected ElementReference NativeElement;

    /// <summary>Enclosing tooltip component when this control is wrapped in an explicit <see cref="CoreTooltip"/>.</summary>
    [CascadingParameter] protected CoreTooltip? ParentTooltip { get; set; }

    /// <summary>Cascaded field description supplied by an enclosing <see cref="CoreHelp"/> component.</summary>
    [CascadingParameter] protected ControlDescription? FieldDescription { get; set; }

    /// <summary>Generated DOM identifier linking this control to its synthesized tooltip description.</summary>
    protected readonly string DescriptionId = "tip-" + Guid.NewGuid().ToString("N");

    /// <summary>Resolves tooltip description text from explicit attributes, cascaded field help, or accessible labels.</summary>
    /// <param name="attributes">Unmatched HTML attributes passed to the component.</param>
    /// <returns>The resolved description string, or empty when none is available.</returns>
    protected string Description(IReadOnlyDictionary<string, object>? attributes)
    {
        if (attributes?.TryGetValue("data-tooltip", out object? explicitHelp) == true) return explicitHelp?.ToString() ?? "";
        if (FieldDescription is not null) return FieldDescription.Text;
        foreach (string key in new[] { "title", "aria-label" })
        {
            if (attributes?.TryGetValue(key, out object? text) == true && text?.ToString() is { } textValue && !string.IsNullOrWhiteSpace(textValue))
                return textValue;
        }

        return "";
    }

    /// <summary>Determines whether this element should automatically synthesize a <see cref="CoreTooltip"/>.</summary>
    /// <param name="attributes">Unmatched HTML attributes passed to the component.</param>
    /// <returns>True when no parent tooltip exists and a non-empty description is present.</returns>
    protected bool NeedsTooltip(IReadOnlyDictionary<string, object>? attributes) => ParentTooltip is null && Description(attributes).Length > 0;

    /// <summary>Transforms unmatched attributes by stripping native <c>title</c> and attaching <c>aria-describedby</c>.</summary>
    /// <param name="attributes">Raw unmatched attributes supplied by the caller.</param>
    /// <returns>Sanitized attribute dictionary for the native element.</returns>
    protected IReadOnlyDictionary<string, object>? HtmlAttributes(IReadOnlyDictionary<string, object>? attributes)
    {
        if (attributes is null) return null;
        Dictionary<string, object> result = new(attributes);
        result.Remove("title");
        if (ParentTooltip is not null) result["aria-describedby"] = ParentTooltip.Id;
        else if (NeedsTooltip(attributes)) result["aria-describedby"] = DescriptionId;
        return result;
    }

    /// <summary>Combines caller-provided inline styles with imperative positioning styles.</summary>
    /// <param name="attributes">Unmatched attributes that may contain a <c>style</c> entry.</param>
    /// <returns>Combined CSS style string.</returns>
    protected string NativeStyle(IReadOnlyDictionary<string, object>? attributes) =>
        WithPosition(attributes?.TryGetValue("style", out object? style) == true ? style?.ToString() : null);

    ElementHandle? Handle;
    string PositionStyle = "";

    /// <summary>Gets the lazily created <see cref="ElementHandle"/> bound to <see cref="NativeElement"/>.</summary>
    public ElementHandle DomElement => Handle ??= new(ElementJavaScript ?? throw new InvalidOperationException("IJSRuntime is not initialized on CoreElement."), () => NativeElement);

    /// <summary>Measures the viewport-relative bounds of the native DOM element.</summary>
    /// <param name="token">Optional cancellation token.</param>
    /// <returns>The measured <see cref="ElementBounds"/>.</returns>
    public ValueTask<ElementBounds> GetBoundsAsync(CancellationToken token = default) => DomElement.GetBoundsAsync(token);

    /// <summary>Applies imperative CSS coordinates to this control and updates the live DOM element.</summary>
    /// <param name="x">Target horizontal coordinate in CSS pixels.</param>
    /// <param name="y">Target vertical coordinate in CSS pixels.</param>
    /// <param name="mode">CSS positioning mode.</param>
    /// <param name="token">Optional cancellation token.</param>
    public async Task SetPositionAsync(double x, double y, ElementPositionMode mode = ElementPositionMode.Fixed, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!double.IsFinite(x) || !double.IsFinite(y)) throw new ArgumentOutOfRangeException(nameof(x));
        PositionStyle = string.Create(CultureInfo.InvariantCulture, $"position:{(mode == ElementPositionMode.Fixed ? "fixed" : "absolute")};left:{x}px;top:{y}px;");
        await InvokeAsync(StateHasChanged);
        await DomElement.SetPositionAsync(x, y, mode, token);
    }

    /// <summary>Appends imperative positioning CSS to an existing style string.</summary>
    /// <param name="style">Base inline CSS string.</param>
    /// <returns>Merged inline CSS string.</returns>
    protected string WithPosition(string? style) => $"{style};{PositionStyle}";

    /// <summary>Moves keyboard focus onto the native element.</summary>
    /// <param name="preventScroll">When true, suppresses browser scroll-into-view on focus.</param>
    /// <returns>Completion task for the focus operation.</returns>
    public ValueTask FocusAsync(bool preventScroll = true) => NativeElement.FocusAsync(preventScroll);

    /// <inheritdoc />
    public virtual async ValueTask DisposeAsync()
    {
        if (Handle is not null) await Handle.DisposeAsync();
    }
}
