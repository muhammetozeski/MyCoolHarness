using System.Collections.Concurrent;
using System.Security.Cryptography;
using MyCoolHarness.MainProject.DataModels;
using Polly;
using Polly.Retry;

namespace MyCoolHarness.MainProject.Services.Transcript;

/// <summary>
/// Persists normal session attachments under <c>UserData\Sessions</c> and isolates ephemeral attachments in RAM under <c>ephemeral://attachment/</c>.
/// </summary>
public sealed class SessionAttachmentService
{
    const bool IsLogEnabled = true;
    const string AttachmentsFolderName = "Attachments";
    const int MaxSafeFileNameLength = 120;
    const int ReadRetryCount = 2;
    const int ReadRetryDelayMs = 50;

    /// <summary>Shared process-wide session attachment service instance.</summary>
    public static readonly SessionAttachmentService Shared = new();

    static readonly ResiliencePipeline FileReadRetryPipeline = BuildFileReadRetryPipeline();

    readonly ConcurrentDictionary<string, EphemeralAttachmentEntry> _ephemeralStore = new(StringComparer.Ordinal);

    /// <summary>Normalizes and stores raw attachment bytes either in RAM for ephemeral sessions or on disk for persistent sessions.</summary>
    /// <param name="sessionId">Owning session identifier.</param>
    /// <param name="isEphemeral">When true, writes zero bytes to disk and stores data under an ephemeral URI.</param>
    /// <param name="fileName">Display filename supplied by the caller or picker.</param>
    /// <param name="rawBytes">Raw payload bytes to inspect and store.</param>
    /// <param name="hintedMimeType">Optional MIME hint used when binary magic detection has no match.</param>
    /// <param name="cancellationToken">Cancellation token guarding asynchronous file persistence.</param>
    /// <returns>Attachment metadata referencing the saved disk path or ephemeral RAM URI.</returns>
    public async Task<AttachmentItem> AddAttachmentFromBytesAsync(
        string sessionId,
        bool isEphemeral,
        string fileName,
        byte[] rawBytes,
        string? hintedMimeType = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(rawBytes);
        cancellationToken.ThrowIfCancellationRequested();

        using IDisposable? scope = isEphemeral ? BeginEphemeralScope() : null;
        AttachmentMimeResult detected = AttachmentMimeDetector.DetectAndNormalize(fileName, rawBytes, hintedMimeType);
        byte[] normalizedBytes = detected.NormalizedBytes ?? [];
        string id = Guid.NewGuid().ToString("N");
        string safeName = SanitizeFileName(detected.NormalizedFileName);
        string mimeType = string.IsNullOrWhiteSpace(detected.MimeType) ? "application/octet-stream" : detected.MimeType;
        string storagePath;

        if (isEphemeral)
        {
            storagePath = $"{AppConstants.EphemeralAttachmentPrefix}{id}";
            byte[] isolatedCopy = normalizedBytes.ToArray();
            _ephemeralStore[storagePath] = new EphemeralAttachmentEntry(sessionId, isolatedCopy);
        }
        else
        {
            string safeSessionId = TranscriptSerializer.ValidateSessionId(sessionId);
            string directory = Path.Combine(AppPaths.SessionsDirectory, safeSessionId, AttachmentsFolderName);
            Directory.CreateDirectory(directory);
            storagePath = Path.Combine(directory, $"{id}_{safeName}");
            await File.WriteAllBytesAsync(storagePath, normalizedBytes, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            Log($"[INFO] Saved attachment '{safeName}' ({mimeType}, {normalizedBytes.Length} bytes) for session '{safeSessionId}'.", isRun: IsLogEnabled);
        }

        return new AttachmentItem
        {
            Id = id,
            FileName = safeName,
            MimeType = mimeType,
            SizeBytes = normalizedBytes.LongLength,
            StoragePath = storagePath,
            IsVisualImage = detected.IsVisualImage,
            Width = detected.Width,
            Height = detected.Height,
            AddedAtUtc = DateTimeOffset.UtcNow
        };
    }

    /// <summary>Reads a file from disk, normalizes its MIME metadata, and attaches it to the target session.</summary>
    /// <param name="sessionId">Owning session identifier.</param>
    /// <param name="isEphemeral">When true, keeps the loaded bytes exclusively in RAM.</param>
    /// <param name="sourceFilePath">Fully qualified path to the source file.</param>
    /// <param name="cancellationToken">Cancellation token guarding asynchronous file reads and writes.</param>
    /// <returns>Attachment metadata referencing the normalized copy.</returns>
    public async Task<AttachmentItem> AddAttachmentFromFileAsync(
        string sessionId,
        bool isEphemeral,
        string sourceFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        string trimmedPath = sourceFilePath.Trim();
        if (!Path.IsPathFullyQualified(trimmedPath))
        {
            throw new ArgumentException("Attachment source file path must be fully qualified.", nameof(sourceFilePath));
        }

        string fullPath = Path.GetFullPath(trimmedPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Attachment source file was not found.", fullPath);
        }

        byte[] rawBytes = await File.ReadAllBytesAsync(fullPath, cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
        return await AddAttachmentFromBytesAsync(sessionId, isEphemeral, Path.GetFileName(fullPath), rawBytes, cancellationToken: cancellationToken)
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Reads raw bytes for an attachment from either the ephemeral RAM store or its persisted disk path.</summary>
    /// <param name="item">Attachment metadata descriptor.</param>
    /// <param name="bytes">Loaded payload bytes when found; otherwise an empty array.</param>
    /// <returns>True when the attachment payload was retrieved; otherwise false.</returns>
    public bool TryReadBytes(AttachmentItem item, out byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(item);
        bytes = [];

        if (string.IsNullOrWhiteSpace(item.StoragePath))
        {
            return false;
        }

        if (item.StoragePath.StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal))
        {
            if (_ephemeralStore.TryGetValue(item.StoragePath, out EphemeralAttachmentEntry? entry))
            {
                bytes = entry.Bytes.ToArray();
                return true;
            }

            return false;
        }

        string trimmedPath = item.StoragePath.Trim();
        if (!Path.IsPathFullyQualified(trimmedPath))
        {
            Log($"[WARN] Rejected relative attachment storage path '{trimmedPath}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }

        try
        {
            string fullPath = Path.GetFullPath(trimmedPath);
            if (!File.Exists(fullPath))
            {
                return false;
            }

            bytes = FileReadRetryPipeline.Execute(static path => File.ReadAllBytes(path), fullPath);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            Log($"[WARN] Failed reading attachment '{trimmedPath}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            bytes = [];
            return false;
        }
    }

    /// <summary>Reads an attachment payload and encodes it as Base64 alongside its canonical MIME type.</summary>
    /// <param name="item">Attachment metadata descriptor.</param>
    /// <param name="base64">Base64-encoded payload when found; otherwise empty.</param>
    /// <param name="mimeType">Canonical MIME type when found; otherwise empty.</param>
    /// <returns>True when the payload was read and encoded; otherwise false.</returns>
    public bool TryReadBase64Payload(AttachmentItem item, out string base64, out string mimeType)
    {
        if (!TryReadBytes(item, out byte[] bytes))
        {
            base64 = string.Empty;
            mimeType = string.Empty;
            return false;
        }

        base64 = Convert.ToBase64String(bytes);
        mimeType = item.MimeType ?? string.Empty;
        return true;
    }

    /// <summary>Zeros and removes every in-memory ephemeral attachment belonging to <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target ephemeral session identifier.</param>
    public void ClearEphemeralSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        foreach (KeyValuePair<string, EphemeralAttachmentEntry> pair in _ephemeralStore)
        {
            if (!string.Equals(pair.Value.SessionId, sessionId, StringComparison.Ordinal))
            {
                continue;
            }

            if (_ephemeralStore.TryRemove(pair.Key, out EphemeralAttachmentEntry? removed))
            {
                CryptographicOperations.ZeroMemory(removed.Bytes);
            }
        }
    }

    /// <summary>Deletes any persisted disk attachments folder for <paramref name="sessionId"/> and clears its ephemeral RAM entries.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    public void DeleteSessionAttachments(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        string normalizedId = sessionId.Trim();
        ClearEphemeralSession(normalizedId);

        if (!TranscriptSerializer.IsSafeSessionId(normalizedId))
        {
            return;
        }

        string sessionFolder = Path.Combine(AppPaths.SessionsDirectory, normalizedId);
        if (!Directory.Exists(sessionFolder))
        {
            return;
        }

        try
        {
            Directory.Delete(sessionFolder, recursive: true);
            Log($"[INFO] Deleted attachments folder for session '{normalizedId}'.", isRun: IsLogEnabled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"[WARN] Could not delete attachments folder for session '{normalizedId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }
    }

    /// <summary>
    /// Reads raw bytes from <paramref name="source"/> (RAM or disk) and stores a fresh independent copy inside <paramref name="targetSessionId"/>.
    /// Used when forking sessions or promoting an ephemeral session onto persistent disk storage.
    /// </summary>
    /// <param name="source">Existing attachment descriptor to clone.</param>
    /// <param name="targetSessionId">Destination session identifier.</param>
    /// <param name="targetIsEphemeral">When true, stores the clone strictly in RAM; otherwise writes to disk.</param>
    /// <param name="cancellationToken">Cancellation token guarding asynchronous file persistence.</param>
    /// <returns>The newly stored attachment descriptor, or null when the source payload could not be read.</returns>
    public async Task<AttachmentItem?> CloneAttachmentForSessionAsync(
        AttachmentItem source,
        string targetSessionId,
        bool targetIsEphemeral,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetSessionId);
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryReadBytes(source, out byte[] rawBytes))
        {
            Log($"[WARN] Could not read attachment '{source.FileName}' while cloning into session '{targetSessionId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return null;
        }

        try
        {
            return await AddAttachmentFromBytesAsync(
                targetSessionId,
                targetIsEphemeral,
                source.FileName,
                rawBytes,
                source.MimeType,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (targetIsEphemeral && rawBytes.Length > 0)
            {
                CryptographicOperations.ZeroMemory(rawBytes);
            }
        }
    }

    static string SanitizeFileName(string? fileName)
    {
        string baseName = string.IsNullOrWhiteSpace(fileName) ? "attachment" : Path.GetFileName(fileName.Trim());
        HashSet<char> invalidChars = [.. Path.GetInvalidFileNameChars()];
        char[] chars = baseName.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (invalidChars.Contains(chars[i]))
            {
                chars[i] = '_';
            }
        }

        string cleaned = new string(chars).Trim(' ', '.');
        if (cleaned.Length == 0)
        {
            return "attachment";
        }

        if (cleaned.Length <= MaxSafeFileNameLength)
        {
            return cleaned;
        }

        string extension = Path.GetExtension(cleaned);
        int maxStem = Math.Max(1, MaxSafeFileNameLength - extension.Length);
        return cleaned[..maxStem] + extension;
    }

    static ResiliencePipeline BuildFileReadRetryPipeline() =>
        new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = ReadRetryCount,
                Delay = TimeSpan.FromMilliseconds(ReadRetryDelayMs),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = static args => ValueTask.FromResult(
                    args.Outcome.Exception is IOException and not FileNotFoundException and not DirectoryNotFoundException)
            })
            .Build();

    sealed record EphemeralAttachmentEntry(string SessionId, byte[] Bytes);
}
