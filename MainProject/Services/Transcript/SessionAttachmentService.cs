using System.Collections.Concurrent;
using System.Security.Cryptography;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Transcript;

/// <summary>
/// Persists normal session attachments under <c>UserData\Sessions</c> and isolates ephemeral attachments in RAM under <c>ephemeral://attachment/</c>.
/// </summary>
public sealed class SessionAttachmentService
{
    const bool IsLogEnabled = true;
    const string AttachmentsFolderName = "Attachments";
    const int MaxSafeFileNameLength = 120;

    /// <summary>Shared process-wide session attachment service instance.</summary>
    public static readonly SessionAttachmentService Shared = new();

    readonly ConcurrentDictionary<string, EphemeralAttachmentEntry> _ephemeralStore = new(StringComparer.Ordinal);

    /// <summary>Normalizes and stores raw attachment bytes either in RAM for ephemeral sessions or on disk for persistent sessions.</summary>
    /// <param name="sessionId">Owning session identifier.</param>
    /// <param name="isEphemeral">When true, writes zero bytes to disk and stores data under an ephemeral URI.</param>
    /// <param name="fileName">Display filename supplied by the caller or picker.</param>
    /// <param name="rawBytes">Raw payload bytes to inspect and store.</param>
    /// <param name="hintedMimeType">Optional MIME hint used when binary magic detection has no match.</param>
    /// <returns>Attachment metadata referencing the saved disk path or ephemeral RAM URI.</returns>
    public async Task<AttachmentItem> AddAttachmentFromBytesAsync(
        string sessionId,
        bool isEphemeral,
        string fileName,
        byte[] rawBytes,
        string? hintedMimeType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(rawBytes);

        using IDisposable? scope = isEphemeral ? BeginEphemeralScope() : null;
        AttachmentMimeResult detected = AttachmentMimeDetector.DetectAndNormalize(fileName, rawBytes, hintedMimeType);
        string id = Guid.NewGuid().ToString("N");
        string safeName = SanitizeFileName(detected.NormalizedFileName);
        string storagePath;

        if (isEphemeral)
        {
            storagePath = $"{AppConstants.EphemeralAttachmentPrefix}{id}";
            byte[] isolatedCopy = detected.NormalizedBytes.ToArray();
            _ephemeralStore[storagePath] = new EphemeralAttachmentEntry(sessionId, isolatedCopy);
        }
        else
        {
            string safeSessionId = TranscriptSerializer.ValidateSessionId(sessionId);
            string directory = Path.Combine(AppPaths.SessionsDirectory, safeSessionId, AttachmentsFolderName);
            Directory.CreateDirectory(directory);
            storagePath = Path.Combine(directory, $"{id}_{safeName}");
            await File.WriteAllBytesAsync(storagePath, detected.NormalizedBytes).ConfigureAwait(false);
            Log($"[INFO] Saved attachment '{safeName}' ({detected.MimeType}, {detected.NormalizedBytes.Length} bytes) for session '{safeSessionId}'.", isRun: IsLogEnabled);
        }

        return new AttachmentItem
        {
            Id = id,
            FileName = safeName,
            MimeType = detected.MimeType,
            SizeBytes = detected.NormalizedBytes.LongLength,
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
    /// <param name="sourceFilePath">Absolute path to the source file.</param>
    /// <returns>Attachment metadata referencing the normalized copy.</returns>
    public async Task<AttachmentItem> AddAttachmentFromFileAsync(string sessionId, bool isEphemeral, string sourceFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFilePath);
        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("Attachment source file was not found.", sourceFilePath);
        }

        byte[] rawBytes = await File.ReadAllBytesAsync(sourceFilePath).ConfigureAwait(false);
        return await AddAttachmentFromBytesAsync(sessionId, isEphemeral, Path.GetFileName(sourceFilePath), rawBytes).ConfigureAwait(false);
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

        if (!File.Exists(item.StoragePath))
        {
            return false;
        }

        bytes = File.ReadAllBytes(item.StoragePath);
        return true;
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
        mimeType = item.MimeType;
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

    static string SanitizeFileName(string fileName)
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

    sealed record EphemeralAttachmentEntry(string SessionId, byte[] Bytes);
}
