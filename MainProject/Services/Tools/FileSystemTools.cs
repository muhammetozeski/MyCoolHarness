using System.Text;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Implements checkpointed filesystem read, write, edit, line-edit, delete, and directory-listing tools.
/// </summary>
static class FileSystemTools
{
    const bool IsLogEnabled = true;
    const int MaxDiffChars = 200_000;
    const int DefaultListLimit = 200;
    const int MaxListLimit = 1_000;

    static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        ".git",
        "node_modules"
    };

    /// <summary>Reads a text file with optional 1-based inclusive line bounds.</summary>
    public static async Task<ToolExecutionResult> ReadFileAsync(string path, int startLine, int endLine, ToolExecutionContext context)
    {
        if (!TryResolvePath(path, context.WorkingDirectory, out string fullPath, out string? pathError))
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid path", ErrorMessage: pathError);
        }

        if (!File.Exists(fullPath))
        {
            return new ToolExecutionResult(false, string.Empty, "File not found", AffectedPath: fullPath, ErrorMessage: $"File not found: {fullPath}");
        }

        string[] lines = await File.ReadAllLinesAsync(fullPath, context.CancellationToken).ConfigureAwait(false);
        if (lines.Length == 0)
        {
            return new ToolExecutionResult(true, $"[File: {fullPath}; empty (0 lines)]", $"Read empty {Path.GetFileName(fullPath)}", AffectedPath: fullPath);
        }

        int effectiveStart = startLine > 0 ? Math.Clamp(startLine, 1, lines.Length) : 1;
        int effectiveEnd = endLine > 0 ? Math.Clamp(endLine, effectiveStart, lines.Length) : lines.Length;
        StringBuilder builder = new();
        builder.AppendLine($"[File: {fullPath}; lines {effectiveStart}-{effectiveEnd} of {lines.Length}]");
        for (int lineNumber = effectiveStart; lineNumber <= effectiveEnd; lineNumber++)
        {
            builder.Append(lineNumber).Append(": ").AppendLine(lines[lineNumber - 1]);
        }

        return new ToolExecutionResult(true, builder.ToString().TrimEnd(), $"Read {Path.GetFileName(fullPath)} ({effectiveStart}-{effectiveEnd}/{lines.Length})", AffectedPath: fullPath);
    }

    /// <summary>Writes full text content to a file atomically after capturing a rollback checkpoint.</summary>
    public static async Task<ToolExecutionResult> WriteFileAsync(string path, string content, ToolExecutionContext context)
    {
        if (!TryResolvePath(path, context.WorkingDirectory, out string fullPath, out string? pathError))
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid path", ErrorMessage: pathError);
        }

        string newText = content ?? string.Empty;
        bool existed = File.Exists(fullPath);
        string? diffBefore = existed ? await ReadDiffPreviewAsync(fullPath, context.CancellationToken).ConfigureAwait(false) : string.Empty;
        FileCheckpointRecord checkpoint = await FileCheckpointService.Shared.CaptureAsync(context.SessionId, fullPath, context.IsEphemeral, context.CancellationToken).ConfigureAwait(false);

        string? parent = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        bool hasBom = existed && HasUtf8Bom(fullPath);
        await WriteAtomicAsync(fullPath, newText, hasBom, context.CancellationToken).ConfigureAwait(false);
        string action = existed ? "Overwrote" : "Created";
        Log($"[FileSystemTools] {action} '{fullPath}' ({newText.Length} chars, checkpoint={checkpoint.CheckpointId}).", isRun: IsLogEnabled);

        return new ToolExecutionResult(
            true,
            $"{action} '{fullPath}' ({newText.Length} chars). Checkpoint: {checkpoint.CheckpointId}",
            $"{action} {Path.GetFileName(fullPath)}",
            AffectedPath: fullPath,
            DiffBefore: diffBefore,
            DiffAfter: TrimDiff(newText),
            CheckpointId: checkpoint.CheckpointId);
    }

    /// <summary>Replaces exact target text inside a file after capturing a rollback checkpoint.</summary>
    public static async Task<ToolExecutionResult> EditFileAsync(
        string path,
        string target,
        string replacement,
        bool replaceAll,
        ToolExecutionContext context)
    {
        if (!TryResolvePath(path, context.WorkingDirectory, out string fullPath, out string? pathError))
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid path", ErrorMessage: pathError);
        }

        if (string.IsNullOrEmpty(target))
        {
            return new ToolExecutionResult(false, string.Empty, "Empty target", AffectedPath: fullPath, ErrorMessage: "target must not be empty.");
        }

        if (!File.Exists(fullPath))
        {
            return new ToolExecutionResult(false, string.Empty, "File not found", AffectedPath: fullPath, ErrorMessage: $"File not found: {fullPath}");
        }

        bool hasBom = HasUtf8Bom(fullPath);
        string original = await File.ReadAllTextAsync(fullPath, context.CancellationToken).ConfigureAwait(false);
        int matchCount = CountOccurrences(original, target);
        if (matchCount == 0)
        {
            return new ToolExecutionResult(false, string.Empty, "Target not found", AffectedPath: fullPath, ErrorMessage: "Exact target text was not found in file.");
        }

        if (matchCount > 1 && !replaceAll)
        {
            return new ToolExecutionResult(false, string.Empty, "Ambiguous target", AffectedPath: fullPath, ErrorMessage: $"Target matched {matchCount} times; supply more context or set replaceAll=true.");
        }

        FileCheckpointRecord checkpoint = await FileCheckpointService.Shared.CaptureAsync(context.SessionId, fullPath, context.IsEphemeral, context.CancellationToken).ConfigureAwait(false);
        string updated = replaceAll
            ? original.Replace(target, replacement ?? string.Empty, StringComparison.Ordinal)
            : ReplaceFirst(original, target, replacement ?? string.Empty);

        await WriteAtomicAsync(fullPath, updated, hasBom, context.CancellationToken).ConfigureAwait(false);
        Log($"[FileSystemTools] Edited '{fullPath}' ({matchCount} replacement(s), checkpoint={checkpoint.CheckpointId}).", isRun: IsLogEnabled);

        return new ToolExecutionResult(
            true,
            $"Edited '{fullPath}' ({(replaceAll ? matchCount : 1)} replacement(s)). Checkpoint: {checkpoint.CheckpointId}",
            $"Edited {Path.GetFileName(fullPath)}",
            AffectedPath: fullPath,
            DiffBefore: TrimDiff(target),
            DiffAfter: TrimDiff(replacement ?? string.Empty),
            CheckpointId: checkpoint.CheckpointId);
    }

    /// <summary>Replaces a 1-based inclusive line range inside a file after capturing a rollback checkpoint.</summary>
    public static async Task<ToolExecutionResult> EditLinesAsync(
        string path,
        int startLine,
        int endLine,
        string newContent,
        ToolExecutionContext context)
    {
        if (!TryResolvePath(path, context.WorkingDirectory, out string fullPath, out string? pathError))
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid path", ErrorMessage: pathError);
        }

        if (!File.Exists(fullPath))
        {
            return new ToolExecutionResult(false, string.Empty, "File not found", AffectedPath: fullPath, ErrorMessage: $"File not found: {fullPath}");
        }

        bool hasBom = HasUtf8Bom(fullPath);
        string raw = await File.ReadAllTextAsync(fullPath, context.CancellationToken).ConfigureAwait(false);
        string newline = raw.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        bool endsWithNewline = raw.EndsWith('\n');
        List<string> lines = [.. raw.Split(["\r\n", "\n"], StringSplitOptions.None)];
        if (endsWithNewline && lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        if (startLine < 1 || endLine < startLine || startLine > lines.Count + 1)
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid line range", AffectedPath: fullPath, ErrorMessage: $"Range {startLine}-{endLine} is invalid for {lines.Count} lines.");
        }

        int clampedEnd = Math.Min(endLine, lines.Count);
        int removeCount = startLine <= lines.Count ? Math.Max(0, clampedEnd - startLine + 1) : 0;
        string beforeSlice = removeCount > 0 ? string.Join(newline, lines.GetRange(startLine - 1, removeCount)) : string.Empty;
        string[] replacementLines = string.IsNullOrEmpty(newContent)
            ? []
            : newContent.Split(["\r\n", "\n"], StringSplitOptions.None);

        FileCheckpointRecord checkpoint = await FileCheckpointService.Shared.CaptureAsync(context.SessionId, fullPath, context.IsEphemeral, context.CancellationToken).ConfigureAwait(false);
        if (removeCount > 0)
        {
            lines.RemoveRange(startLine - 1, removeCount);
        }

        lines.InsertRange(startLine - 1, replacementLines);
        string updated = string.Join(newline, lines) + (endsWithNewline ? newline : string.Empty);
        await WriteAtomicAsync(fullPath, updated, hasBom, context.CancellationToken).ConfigureAwait(false);
        Log($"[FileSystemTools] Replaced lines {startLine}-{clampedEnd} in '{fullPath}' (checkpoint={checkpoint.CheckpointId}).", isRun: IsLogEnabled);

        return new ToolExecutionResult(
            true,
            $"Replaced lines {startLine}-{clampedEnd} in '{fullPath}' with {replacementLines.Length} line(s). Checkpoint: {checkpoint.CheckpointId}",
            $"Edited lines {startLine}-{clampedEnd} in {Path.GetFileName(fullPath)}",
            AffectedPath: fullPath,
            DiffBefore: TrimDiff(beforeSlice),
            DiffAfter: TrimDiff(newContent ?? string.Empty),
            CheckpointId: checkpoint.CheckpointId);
    }

    /// <summary>Deletes a file (with mandatory pre-delete checkpoint) or a non-protected directory.</summary>
    public static async Task<ToolExecutionResult> DeletePathAsync(string path, ToolExecutionContext context)
    {
        if (!TryResolvePath(path, context.WorkingDirectory, out string fullPath, out string? pathError))
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid path", ErrorMessage: pathError);
        }

        string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        string? root = Path.GetPathRoot(trimmed);
        if (!string.IsNullOrEmpty(root) && string.Equals(trimmed, Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))
        {
            return new ToolExecutionResult(false, string.Empty, "Refused root delete", AffectedPath: fullPath, ErrorMessage: "Deleting a drive root is forbidden.");
        }

        if (AppPaths.IsUnsafeDefaultWorkingDirectory(trimmed))
        {
            return new ToolExecutionResult(false, string.Empty, "Refused protected delete", AffectedPath: fullPath, ErrorMessage: "Deleting protected system or application directories is forbidden.");
        }

        if (File.Exists(fullPath))
        {
            string? diffBefore = await ReadDiffPreviewAsync(fullPath, context.CancellationToken).ConfigureAwait(false);
            FileCheckpointRecord checkpoint = await FileCheckpointService.Shared.CaptureAsync(context.SessionId, fullPath, context.IsEphemeral, context.CancellationToken).ConfigureAwait(false);
            File.Delete(fullPath);
            Log($"[FileSystemTools] Deleted file '{fullPath}' (checkpoint={checkpoint.CheckpointId}).", LogLevel.Warning, isRun: IsLogEnabled);
            return new ToolExecutionResult(
                true,
                $"Deleted file '{fullPath}'. Checkpoint: {checkpoint.CheckpointId}",
                $"Deleted {Path.GetFileName(fullPath)}",
                AffectedPath: fullPath,
                DiffBefore: diffBefore,
                DiffAfter: string.Empty,
                CheckpointId: checkpoint.CheckpointId);
        }

        if (Directory.Exists(fullPath))
        {
            Directory.Delete(fullPath, recursive: true);
            Log($"[FileSystemTools] Deleted directory '{fullPath}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return new ToolExecutionResult(true, $"Deleted directory '{fullPath}'.", $"Deleted directory {Path.GetFileName(trimmed)}", AffectedPath: fullPath);
        }

        return new ToolExecutionResult(false, string.Empty, "Path not found", AffectedPath: fullPath, ErrorMessage: $"Path not found: {fullPath}");
    }

    /// <summary>Lists directory entries with size and modification timestamps.</summary>
    public static Task<ToolExecutionResult> ListDirectoryAsync(string? path, int maxEntries, bool recursive, ToolExecutionContext context)
    {
        string targetInput = string.IsNullOrWhiteSpace(path) ? context.WorkingDirectory : path;
        if (!TryResolvePath(targetInput, context.WorkingDirectory, out string fullPath, out string? pathError))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Invalid path", ErrorMessage: pathError));
        }

        if (!Directory.Exists(fullPath))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Directory not found", AffectedPath: fullPath, ErrorMessage: $"Directory not found: {fullPath}"));
        }

        int limit = Math.Clamp(maxEntries <= 0 ? DefaultListLimit : maxEntries, 1, MaxListLimit);
        StringBuilder builder = new();
        int count = 0;
        bool truncated = false;
        builder.AppendLine($"[Directory: {fullPath}]");
        EnumerateEntries(fullPath, fullPath, recursive, limit, builder, ref count, ref truncated);

        if (truncated)
        {
            builder.AppendLine($"... [Output capped at {limit} entries]");
        }

        return Task.FromResult(new ToolExecutionResult(true, builder.ToString().TrimEnd(), $"Listed {count} entries in {Path.GetFileName(Path.TrimEndingDirectorySeparator(fullPath))}", AffectedPath: fullPath));
    }

    internal static bool TryResolvePath(string rawPath, string workingDirectory, out string fullPath, out string? error)
    {
        fullPath = string.Empty;
        error = null;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            error = "Path must not be empty.";
            return false;
        }

        try
        {
            string baseDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
                ? workingDirectory
                : AppPaths.ResolveDefaultWorkingDirectory();
            fullPath = Path.IsPathRooted(rawPath)
                ? Path.GetFullPath(rawPath)
                : Path.GetFullPath(Path.Combine(baseDir, rawPath));
            return true;
        }
        catch (Exception ex)
        {
            error = $"Invalid path '{rawPath}': {ex.Message}";
            return false;
        }
    }

    static void EnumerateEntries(
        string root,
        string current,
        bool recursive,
        int limit,
        StringBuilder builder,
        ref int count,
        ref bool truncated)
    {
        IEnumerable<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(current).OrderBy(static p => p, StringComparer.OrdinalIgnoreCase);
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        foreach (string entry in entries)
        {
            if (count >= limit)
            {
                truncated = true;
                return;
            }

            string name = Path.GetFileName(entry);
            string relative = Path.GetRelativePath(root, entry);
            if (Directory.Exists(entry))
            {
                if (recursive && SkippedDirectoryNames.Contains(name))
                {
                    continue;
                }

                builder.AppendLine($"[DIR]  {relative}/");
                count++;
                if (recursive && count < limit)
                {
                    EnumerateEntries(root, entry, recursive: true, limit, builder, ref count, ref truncated);
                }
            }
            else
            {
                FileInfo info = new(entry);
                builder.AppendLine($"[FILE] {relative} ({info.Length} bytes, {info.LastWriteTimeUtc:yyyy-MM-ddTHH:mm:ssZ})");
                count++;
            }
        }
    }

    static async Task WriteAtomicAsync(string fullPath, string content, bool includeBom, CancellationToken cancellationToken)
    {
        string tempPath = $"{fullPath}.{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(includeBom), cancellationToken).ConfigureAwait(false);
        File.Move(tempPath, fullPath, overwrite: true);
    }

    static bool HasUtf8Bom(string path)
    {
        Span<byte> header = stackalloc byte[3];
        using FileStream stream = File.OpenRead(path);
        return stream.Read(header) == 3 && header[0] == 0xEF && header[1] == 0xBB && header[2] == 0xBF;
    }

    static async Task<string?> ReadDiffPreviewAsync(string fullPath, CancellationToken cancellationToken)
    {
        FileInfo info = new(fullPath);
        if (info.Length > MaxDiffChars * 2L)
        {
            return $"[Binary or large file: {info.Length} bytes]";
        }

        return TrimDiff(await File.ReadAllTextAsync(fullPath, cancellationToken).ConfigureAwait(false));
    }

    static string TrimDiff(string text) =>
        text.Length <= MaxDiffChars ? text : text[..MaxDiffChars] + "\n... [diff truncated]";

    static int CountOccurrences(string source, string target)
    {
        int count = 0;
        int index = 0;
        while ((index = source.IndexOf(target, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += target.Length;
        }

        return count;
    }

    static string ReplaceFirst(string source, string target, string replacement)
    {
        int index = source.IndexOf(target, StringComparison.Ordinal);
        return index < 0 ? source : string.Concat(source.AsSpan(0, index), replacement, source.AsSpan(index + target.Length));
    }
}
