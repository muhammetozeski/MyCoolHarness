using System.Collections.Concurrent;
using System.Text;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Truncates oversized tool outputs above 12,000 characters and stores the full payload on disk or in ephemeral RAM
/// for paged retrieval via <c>ReadToolOutput</c>.
/// </summary>
public sealed class ToolOutputGuard
{
    const bool IsLogEnabled = true;
    const int PreviewHeadChars = 7_500;
    const int PreviewTailChars = 3_500;
    const int DefaultReadLength = 8_000;
    const int MaxReadLength = 50_000;

    /// <summary>Maximum character count returned inline before output is truncated and paged.</summary>
    public const int MaxInlineChars = 12_000;

    /// <summary>Shared singleton instance.</summary>
    public static readonly ToolOutputGuard Shared = new();

    static readonly string DiskRoot = Path.Combine(AppPaths.AppCache, "ToolOutputs");

    readonly ConcurrentDictionary<string, string> _ephemeralOutputs = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the output inline when within <see cref="MaxInlineChars"/>, or saves the full text and returns a truncated
    /// preview containing a reference for paged reads.
    /// </summary>
    /// <param name="sessionId">Owning session identifier.</param>
    /// <param name="toolName">Name of the tool that produced the output.</param>
    /// <param name="rawOutput">Full raw tool output text.</param>
    /// <param name="isEphemeral">When true, stores the full output in RAM under <c>ephemeral://tool-output/</c> with zero disk writes.</param>
    /// <returns>Display text, optional full-output storage reference, total length, and truncation flag.</returns>
    public (string DisplayOutput, string? FullOutputRef, int FullOutputLength, bool IsTruncated) GuardOutput(
        string sessionId,
        string toolName,
        string rawOutput,
        bool isEphemeral)
    {
        using IDisposable? ephemeralScope = isEphemeral ? BeginEphemeralScope() : null;
        string text = rawOutput ?? string.Empty;
        if (text.Length <= MaxInlineChars)
        {
            return (text, null, text.Length, false);
        }

        string safeSession = SanitizeSegment(sessionId);
        string outputId = Guid.NewGuid().ToString("N");
        string storageRef;

        if (isEphemeral)
        {
            storageRef = $"{AppConstants.EphemeralToolOutputPrefix}{safeSession}/{outputId}";
            _ephemeralOutputs[storageRef] = text;
        }
        else
        {
            string sessionDirectory = Path.Combine(DiskRoot, safeSession);
            Directory.CreateDirectory(sessionDirectory);
            storageRef = Path.Combine(sessionDirectory, $"{outputId}.txt");
            string tempPath = storageRef + ".tmp";
            File.WriteAllText(tempPath, text, new UTF8Encoding(false));
            File.Move(tempPath, storageRef, overwrite: true);
        }

        int omittedChars = text.Length - PreviewHeadChars - PreviewTailChars;
        string banner =
            $"\n\n... [TRUNCATED: {omittedChars} chars omitted; total={text.Length}; tool={toolName}; " +
            $"outputRef={storageRef}; call ReadToolOutput(outputRef, offset, length) to inspect] ...\n\n";
        string preview = text[..PreviewHeadChars] + banner + text[^PreviewTailChars..];

        Log($"[ToolOutputGuard] Stored truncated output for tool={toolName}, length={text.Length}, ephemeral={isEphemeral}.", isRun: IsLogEnabled);
        return (preview, storageRef, text.Length, true);
    }

    /// <summary>Reads a bounded character slice from a previously stored tool output reference.</summary>
    /// <param name="outputRef">Disk path under <c>AppCache\ToolOutputs</c> or <c>ephemeral://tool-output/</c> URI.</param>
    /// <param name="offset">Zero-based character offset to begin reading from.</param>
    /// <param name="length">Requested slice length in characters (clamped to 1..50,000).</param>
    /// <returns>Tool result containing the requested character slice and pagination metadata.</returns>
    public ToolExecutionResult ReadOutput(string outputRef, int offset = 0, int length = DefaultReadLength)
    {
        if (string.IsNullOrWhiteSpace(outputRef))
        {
            return new ToolExecutionResult(false, string.Empty, "Missing outputRef", ErrorMessage: "outputRef is required.");
        }

        string? content = LoadContent(outputRef.Trim(), out string? error);
        if (content is null)
        {
            return new ToolExecutionResult(false, string.Empty, "Tool output not found", ErrorMessage: error);
        }

        int clampedLength = Math.Clamp(length <= 0 ? DefaultReadLength : length, 1, MaxReadLength);
        int clampedOffset = Math.Clamp(offset, 0, content.Length);
        int remaining = content.Length - clampedOffset;
        int take = Math.Min(remaining, clampedLength);
        int nextOffset = clampedOffset + take;
        bool hasMore = nextOffset < content.Length;

        string header = $"[outputRef={outputRef}; offset={clampedOffset}; returned={take}; total={content.Length}; hasMore={hasMore}; nextOffset={nextOffset}]\n";
        string slice = take > 0 ? content.Substring(clampedOffset, take) : string.Empty;
        return new ToolExecutionResult(true, header + slice, $"Read {take} chars at offset {clampedOffset}/{content.Length}");
    }

    /// <summary>Releases all in-memory ephemeral outputs associated with the specified session.</summary>
    /// <param name="sessionId">Session identifier to purge from RAM.</param>
    public void ClearEphemeralSession(string sessionId)
    {
        string prefix = $"{AppConstants.EphemeralToolOutputPrefix}{SanitizeSegment(sessionId)}/";
        foreach (string key in _ephemeralOutputs.Keys)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal))
            {
                _ephemeralOutputs.TryRemove(key, out _);
            }
        }
    }

    string? LoadContent(string outputRef, out string? error)
    {
        error = null;
        if (outputRef.StartsWith(AppConstants.EphemeralToolOutputPrefix, StringComparison.Ordinal))
        {
            if (_ephemeralOutputs.TryGetValue(outputRef, out string? ephemeralText))
            {
                return ephemeralText;
            }

            error = "Ephemeral tool output was not found or has already been cleared.";
            return null;
        }

        string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(DiskRoot));
        string candidateFull;
        try
        {
            candidateFull = Path.GetFullPath(outputRef);
        }
        catch (Exception ex)
        {
            error = $"Invalid outputRef path: {ex.Message}";
            return null;
        }

        if (!candidateFull.StartsWith(rootFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            error = "Access denied: outputRef must point inside the harness ToolOutputs cache.";
            return null;
        }

        if (!File.Exists(candidateFull))
        {
            error = $"Tool output file not found: {candidateFull}";
            return null;
        }

        return File.ReadAllText(candidateFull, Encoding.UTF8);
    }

    internal static string SanitizeSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "default";
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        StringBuilder builder = new(value.Length);
        foreach (char character in value)
        {
            builder.Append(Array.IndexOf(invalid, character) >= 0 || character is '/' or '\\' or ':' ? '_' : character);
        }

        string cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? "default" : cleaned;
    }
}
