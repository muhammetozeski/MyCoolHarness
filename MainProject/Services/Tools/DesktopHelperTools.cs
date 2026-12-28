using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Platform;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Provides screen capture and system clipboard tools routed through <see cref="DesktopWindowBridge"/>.
/// </summary>
static class DesktopHelperTools
{
    const bool IsLogEnabled = true;

    /// <summary>Captures the primary desktop screen as a PNG image embedded directly in the tool result.</summary>
    /// <returns>Tool result carrying <c>InlineImageBase64</c> and <c>InlineImageMimeType = "image/png"</c>.</returns>
    public static async Task<ToolExecutionResult> CaptureScreenAsync()
    {
        (byte[] PngBytes, int Width, int Height)? capture = await DesktopWindowBridge.CaptureScreenAsync().ConfigureAwait(false);
        if (capture is null || capture.Value.PngBytes.Length == 0)
        {
            return new ToolExecutionResult(
                false,
                string.Empty,
                "Screen capture unavailable",
                ErrorMessage: "Host screen capture handler returned no image.");
        }

        string base64 = Convert.ToBase64String(capture.Value.PngBytes);
        string message = $"Captured primary screen: {capture.Value.Width}x{capture.Value.Height} PNG ({capture.Value.PngBytes.Length} bytes).";
        Log($"[DesktopHelperTools] {message}", isRun: IsLogEnabled);
        return new ToolExecutionResult(
            true,
            message,
            $"Captured {capture.Value.Width}x{capture.Value.Height}",
            InlineImageBase64: base64,
            InlineImageMimeType: "image/png");
    }

    /// <summary>Reads text, writes text, or reads an image from the system clipboard via the host bridge.</summary>
    /// <param name="action">One of <c>read_text</c>, <c>write_text</c>, or <c>read_image</c>.</param>
    /// <param name="text">Text payload required when <paramref name="action"/> is <c>write_text</c>.</param>
    /// <returns>Tool result containing clipboard text or an embedded image payload.</returns>
    public static async Task<ToolExecutionResult> ExecuteClipboardAsync(string action, string? text)
    {
        string normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        switch (normalized)
        {
            case "read_text":
            {
                string? clipboardText = await DesktopWindowBridge.ReadClipboardTextAsync().ConfigureAwait(false);
                if (clipboardText is null)
                {
                    return new ToolExecutionResult(true, string.Empty, "Clipboard text empty");
                }

                return new ToolExecutionResult(true, clipboardText, $"Read {clipboardText.Length} clipboard char(s)");
            }
            case "write_text":
            {
                string payload = text ?? string.Empty;
                await DesktopWindowBridge.WriteClipboardTextAsync(payload).ConfigureAwait(false);
                Log($"[DesktopHelperTools] Wrote {payload.Length} char(s) to clipboard.", isRun: IsLogEnabled);
                return new ToolExecutionResult(true, $"Wrote {payload.Length} character(s) to the clipboard.", $"Wrote {payload.Length} clipboard char(s)");
            }
            case "read_image":
            {
                (byte[] Bytes, string MimeType, string SuggestedFileName)? image = await DesktopWindowBridge.ReadClipboardImageAsync().ConfigureAwait(false);
                if (image is null || image.Value.Bytes.Length == 0)
                {
                    return new ToolExecutionResult(false, string.Empty, "No clipboard image", ErrorMessage: "Clipboard does not contain an image or host handler is unavailable.");
                }

                string base64 = Convert.ToBase64String(image.Value.Bytes);
                string message = $"Read clipboard image '{image.Value.SuggestedFileName}' ({image.Value.MimeType}, {image.Value.Bytes.Length} bytes).";
                return new ToolExecutionResult(
                    true,
                    message,
                    $"Read clipboard image ({image.Value.Bytes.Length} bytes)",
                    InlineImageBase64: base64,
                    InlineImageMimeType: image.Value.MimeType);
            }
            default:
                return new ToolExecutionResult(
                    false,
                    string.Empty,
                    "Invalid clipboard action",
                    ErrorMessage: $"Unsupported action '{action}'. Use read_text, write_text, or read_image.");
        }
    }
}
