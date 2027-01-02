using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.Services.Platform;
using MyCoolHarness.MainProject.Services.Tools;

namespace MyCoolHarness.MainProject.Services.Transcript;

/// <summary>
/// Manages encrypted <c>.mch</c> session transcripts on disk via <see cref="SessionCryptoService"/> while isolating ephemeral sessions strictly in RAM.
/// </summary>
public sealed class TranscriptStore
{
    const bool IsLogEnabled = true;
    const string SessionFileExtension = ".mch";
    const int DeleteRetryAttempts = 3;
    const int DeleteRetryDelayMs = 40;

    /// <summary>Shared process-wide transcript store instance.</summary>
    public static readonly TranscriptStore Shared = new();

    readonly object _storeLock = new();
    readonly ConcurrentDictionary<string, HarnessSession> _ephemeralSessions = new(StringComparer.Ordinal);

    /// <summary>Lists all in-memory ephemeral sessions and persisted disk sessions, marking locked vaults without throwing.</summary>
    /// <returns>Summaries ordered pinned-first, then newest-first by <see cref="SessionSummary.UpdatedAtUtc"/>.</returns>
    public IReadOnlyList<SessionSummary> ListSummaries()
    {
        List<SessionSummary> summaries = [.. _ephemeralSessions.Values.Select(TranscriptSerializer.BuildSummary)];
        if (Directory.Exists(AppPaths.SessionsDirectory))
        {
            foreach (string filePath in Directory.EnumerateFiles(AppPaths.SessionsDirectory, "*" + SessionFileExtension))
            {
                if (TryBuildDiskSummary(filePath) is { } summary) summaries.Add(summary);
            }
        }

        return [.. summaries.OrderByDescending(static s => s.IsPinned).ThenByDescending(static s => s.UpdatedAtUtc)];
    }

    /// <summary>Creates a new persistent or RAM-only ephemeral session and stores it immediately.</summary>
    /// <param name="workingDirectory">Workspace root directory assigned to the session.</param>
    /// <param name="providerKind">Initial LLM provider backend.</param>
    /// <param name="modelId">Initial model identifier.</param>
    /// <param name="thinkingLevel">Initial reasoning effort setting.</param>
    /// <param name="isEphemeral">When true, keeps the session strictly in RAM with zero disk writes.</param>
    /// <param name="title">Optional initial display title.</param>
    /// <returns>The created session instance.</returns>
    public HarnessSession CreateSession(
        string workingDirectory, LlmProviderKind providerKind, string modelId,
        ThinkingLevel thinkingLevel = ThinkingLevel.High, bool isEphemeral = false, string? title = null)
    {
        using IDisposable? scope = isEphemeral ? BeginEphemeralScope() : null;
        string resolvedDir = string.IsNullOrWhiteSpace(workingDirectory) ? AppPaths.ResolveDefaultWorkingDirectory() : workingDirectory;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        HarnessSession session = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = string.IsNullOrWhiteSpace(title) ? Strings.SessionUntitled : title.Trim(),
            WorkingDirectory = resolvedDir,
            ProviderKind = providerKind,
            ModelId = modelId,
            ThinkingLevel = thinkingLevel,
            IsEphemeral = isEphemeral,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        SaveSession(session);
        Log($"[INFO] Created session '{session.Id}' (provider={providerKind}, ephemeral={isEphemeral}).", isRun: IsLogEnabled);
        return session;
    }

    /// <summary>Loads a session from RAM or decrypts its <c>.mch</c> file from disk.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>The loaded session, or null when missing, invalid, or locked by a password.</returns>
    public HarnessSession? LoadSession(string sessionId)
    {
        if (!TranscriptSerializer.IsSafeSessionId(sessionId)) return null;
        string normalizedId = sessionId.Trim();
        if (_ephemeralSessions.TryGetValue(normalizedId, out HarnessSession? ephemeral)) return ephemeral;

        string filePath = GetSessionFilePath(normalizedId);
        return File.Exists(filePath) ? TryReadDiskSession(filePath, normalizedId, out _) : null;
    }

    /// <summary>Saves an ephemeral session in RAM or encrypts and atomically writes a persistent session to disk.</summary>
    /// <param name="session">Session instance to save.</param>
    public void SaveSession(HarnessSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        string safeId = TranscriptSerializer.ValidateSessionId(session.Id);
        session.UpdatedAtUtc = DateTimeOffset.UtcNow;

        if (session.IsEphemeral)
        {
            _ephemeralSessions[safeId] = session;
            return;
        }

        byte[] plainBytes = TranscriptSerializer.SerializeSession(session);
        try
        {
            string encryptedEnvelope = SessionCryptoService.Shared.EncryptSessionBytes(plainBytes);
            lock (_storeLock)
            {
                Directory.CreateDirectory(AppPaths.SessionsDirectory);
                SessionCryptoService.WriteTextAtomic(GetSessionFilePath(safeId), encryptedEnvelope);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    /// <summary>Updates a session's display title and saves the change.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="title">New non-empty title.</param>
    /// <returns>True when the session was found and updated; otherwise false.</returns>
    public bool RenameSession(string sessionId, string title)
    {
        if (string.IsNullOrWhiteSpace(title) || LoadSession(sessionId) is not { } session) return false;
        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        session.Title = title.Trim();
        SaveSession(session);
        Log($"[INFO] Renamed session '{session.Id}'.", isRun: IsLogEnabled);
        return true;
    }

    /// <summary>Persists the AI Studio conversation URL associated with a session.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="url">Conversation URL reported by the browser bridge.</param>
    /// <returns>True when the session was found and updated; otherwise false.</returns>
    public bool UpdateAiStudioPromptUrl(string sessionId, string url)
    {
        if (LoadSession(sessionId) is not { } session) return false;
        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        session.AiStudioPromptUrl = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        SaveSession(session);
        return true;
    }

    /// <summary>Deletes a session from RAM and/or disk along with its attachments, checkpoints, shell, and browser window.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>True when a matching ephemeral or disk session existed and was removed; otherwise false.</returns>
    public bool DeleteSession(string sessionId)
    {
        if (!TranscriptSerializer.IsSafeSessionId(sessionId)) return false;
        string normalizedId = sessionId.Trim();
        bool removedEphemeral = false;

        if (_ephemeralSessions.TryRemove(normalizedId, out HarnessSession? removed))
        {
            removed.Messages.Clear();
            removed.Title = string.Empty;
            removedEphemeral = true;
        }

        bool deletedDisk = DeleteSessionFileWithRetry(GetSessionFilePath(normalizedId));
        SessionAttachmentService.Shared.DeleteSessionAttachments(normalizedId);
        ToolOutputGuard.Shared.ClearEphemeralSession(normalizedId);
        FileCheckpointService.Shared.ClearEphemeralSession(normalizedId);
        FireBackgroundSessionCleanup(normalizedId);

        if (!removedEphemeral && !deletedDisk) return false;
        Log($"[INFO] Deleted session '{normalizedId}' (ephemeral={removedEphemeral}, disk={deletedDisk}).", isRun: IsLogEnabled);
        return true;
    }

    /// <summary>Deletes unlocked, non-pinned, non-favorite, non-readonly sessions containing zero messages.</summary>
    /// <param name="keepSessionId">Optional session identifier excluded from bulk deletion.</param>
    /// <returns>Number of sessions deleted.</returns>
    public int DeleteEmptySessions(string? keepSessionId = null) =>
        DeleteMatchingSessions(static s => !s.IsLockedByPassword && !s.IsPinned && !s.IsFavorite && !s.IsReadOnly && s.MessageCount == 0, keepSessionId);

    /// <summary>Deletes unlocked, non-readonly archived sessions.</summary>
    /// <param name="keepSessionId">Optional session identifier excluded from bulk deletion.</param>
    /// <returns>Number of archived sessions deleted.</returns>
    public int DeleteArchivedSessions(string? keepSessionId = null) =>
        DeleteMatchingSessions(static s => !s.IsLockedByPassword && !s.IsReadOnly && s.IsArchived, keepSessionId);

    /// <summary>Creates a deep-cloned independent branch of <paramref name="sourceSessionId"/> up to an optional message boundary.</summary>
    /// <param name="sourceSessionId">Source session identifier to fork or duplicate.</param>
    /// <param name="upToMessageId">Optional inclusive message identifier where the fork ends; null duplicates the full session.</param>
    /// <param name="customTitle">Optional custom title for the forked session.</param>
    /// <param name="ct">Cancellation token guarding asynchronous attachment cloning.</param>
    /// <returns>The newly persisted or RAM-stored forked session, or null when the source session could not be loaded.</returns>
    public async Task<HarnessSession?> ForkSessionAsync(
        string sourceSessionId, string? upToMessageId = null, string? customTitle = null, CancellationToken ct = default)
    {
        if (LoadSession(sourceSessionId) is not { } source) return null;
        using IDisposable? scope = source.IsEphemeral ? BeginEphemeralScope() : null;

        int takeCount = TranscriptSerializer.ResolveForkTakeCount(source.Messages, upToMessageId);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string baseTitle = string.IsNullOrWhiteSpace(source.Title) ? Strings.SessionUntitled : source.Title.Trim();

        HarnessSession forked = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = !string.IsNullOrWhiteSpace(customTitle) ? customTitle.Trim() : $"{baseTitle} (Fork)",
            WorkingDirectory = source.WorkingDirectory,
            ProviderKind = source.ProviderKind,
            ModelId = source.ModelId,
            ThinkingLevel = source.ThinkingLevel,
            IsEphemeral = source.IsEphemeral,
            AiStudioPromptUrl = null,
            ParentSessionId = source.Id,
            ForkedFromMessageId = upToMessageId,
            Tags = [.. source.Tags],
            SessionNotes = source.SessionNotes,
            CustomSystemPromptOverride = source.CustomSystemPromptOverride,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        for (int i = 0; i < takeCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            ChatMessage original = source.Messages[i];
            ChatMessage cloned = TranscriptSerializer.CloneMessage(original);
            cloned.Attachments.Clear();
            foreach (AttachmentItem attachment in original.Attachments)
            {
                if (await SessionAttachmentService.Shared.CloneAttachmentForSessionAsync(attachment, forked.Id, forked.IsEphemeral, ct).ConfigureAwait(false) is { } copy)
                {
                    cloned.Attachments.Add(copy);
                }
            }

            forked.Messages.Add(cloned);
        }

        SaveSession(forked);
        Log($"[INFO] Forked session '{source.Id}' -> '{forked.Id}' ({forked.Messages.Count} message(s), ephemeral={forked.IsEphemeral}).", isRun: IsLogEnabled);
        return forked;
    }

    /// <summary>Promotes a RAM-only ephemeral session to an encrypted <c>.mch</c> disk session and materializes its RAM attachments onto disk.</summary>
    /// <param name="sessionId">Target ephemeral session identifier.</param>
    /// <param name="ct">Cancellation token guarding asynchronous attachment writes.</param>
    /// <returns>The promoted persistent session, or null when no matching ephemeral session exists.</returns>
    public async Task<HarnessSession?> ConvertEphemeralToPersistentAsync(string sessionId, CancellationToken ct = default)
    {
        if (!TranscriptSerializer.IsSafeSessionId(sessionId)) return null;
        string normalizedId = sessionId.Trim();
        if (!_ephemeralSessions.TryGetValue(normalizedId, out HarnessSession? session) || !session.IsEphemeral) return null;

        List<List<AttachmentItem>> backupAttachments = [];
        foreach (ChatMessage message in session.Messages)
        {
            backupAttachments.Add([.. message.Attachments]);
            List<AttachmentItem> materialized = [];
            foreach (AttachmentItem attachment in message.Attachments)
            {
                ct.ThrowIfCancellationRequested();
                if (attachment.StoragePath.StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal))
                {
                    if (await SessionAttachmentService.Shared.CloneAttachmentForSessionAsync(attachment, normalizedId, targetIsEphemeral: false, ct).ConfigureAwait(false) is { } persisted)
                    {
                        materialized.Add(persisted);
                    }
                }
                else
                {
                    materialized.Add(attachment);
                }
            }

            message.Attachments = materialized;
        }

        session.IsEphemeral = false;
        try
        {
            SaveSession(session);
        }
        catch
        {
            session.IsEphemeral = true;
            for (int i = 0; i < session.Messages.Count && i < backupAttachments.Count; i++) session.Messages[i].Attachments = backupAttachments[i];
            throw;
        }

        _ephemeralSessions.TryRemove(normalizedId, out _);
        SessionAttachmentService.Shared.ClearEphemeralSession(normalizedId);
        ToolOutputGuard.Shared.ClearEphemeralSession(normalizedId);
        FileCheckpointService.Shared.ClearEphemeralSession(normalizedId);
        Log($"[INFO] Promoted ephemeral session '{normalizedId}' to persistent encrypted storage.", isRun: IsLogEnabled);
        return session;
    }

    /// <summary>Updates pin, favorite, archive, or read-only flags on a stored session.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="isPinned">Optional new pin state.</param>
    /// <param name="isFavorite">Optional new favorite state.</param>
    /// <param name="isArchived">Optional new archive state.</param>
    /// <param name="isReadOnly">Optional new read-only state.</param>
    /// <returns>True when the session was found and updated; otherwise false.</returns>
    public bool UpdateSessionFlags(string sessionId, bool? isPinned = null, bool? isFavorite = null, bool? isArchived = null, bool? isReadOnly = null)
    {
        if (LoadSession(sessionId) is not { } session) return false;
        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        if (isPinned.HasValue) session.IsPinned = isPinned.Value;
        if (isFavorite.HasValue) session.IsFavorite = isFavorite.Value;
        if (isArchived.HasValue) session.IsArchived = isArchived.Value;
        if (isReadOnly.HasValue) session.IsReadOnly = isReadOnly.Value;
        SaveSession(session);
        return true;
    }

    /// <summary>Updates organizational tags, scratchpad notes, and per-session system prompt instructions.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="tags">Optional replacement tag collection.</param>
    /// <param name="notes">Optional replacement session scratchpad notes.</param>
    /// <param name="customSystemPrompt">Optional replacement per-session system prompt override.</param>
    /// <returns>True when the session was found and updated; otherwise false.</returns>
    public bool UpdateSessionMetadata(string sessionId, IEnumerable<string>? tags = null, string? notes = null, string? customSystemPrompt = null)
    {
        if (LoadSession(sessionId) is not { } session) return false;
        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        if (tags is not null) session.Tags = TranscriptSerializer.NormalizeTags(tags);
        if (notes is not null) session.SessionNotes = notes;
        if (customSystemPrompt is not null) session.CustomSystemPromptOverride = customSystemPrompt;
        SaveSession(session);
        return true;
    }

    /// <summary>Performs a case-insensitive full-text search across metadata and message content of all unlocked sessions.</summary>
    /// <param name="query">Search text to locate.</param>
    /// <returns>Matching search hits ordered by match count descending, then update timestamp descending.</returns>
    public IReadOnlyList<SessionSearchHit> SearchSessions(string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        string needle = query.Trim();
        List<(SessionSearchHit Hit, DateTimeOffset UpdatedAt)> matches = [];

        foreach (HarnessSession session in EnumerateUnlockedSessions())
        {
            (int count, string snippet) = TranscriptSerializer.ScanSessionForQuery(session, needle);
            if (count <= 0) continue;
            string title = string.IsNullOrWhiteSpace(session.Title) ? Strings.SessionUntitled : session.Title;
            matches.Add((new SessionSearchHit(session.Id, title, snippet, count), session.UpdatedAtUtc));
        }

        return [.. matches
            .OrderByDescending(static entry => entry.Hit.MatchCount)
            .ThenByDescending(static entry => entry.UpdatedAt)
            .Select(static entry => entry.Hit)];
    }

    /// <summary>Drops an ephemeral session and all of its ephemeral RAM attachments.</summary>
    /// <param name="sessionId">Target ephemeral session identifier.</param>
    public void ClearEphemeralSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        string normalizedId = sessionId.Trim();
        if (_ephemeralSessions.TryRemove(normalizedId, out HarnessSession? removed))
        {
            removed.Messages.Clear();
            removed.Title = string.Empty;
        }

        SessionAttachmentService.Shared.ClearEphemeralSession(normalizedId);
        ToolOutputGuard.Shared.ClearEphemeralSession(normalizedId);
        FileCheckpointService.Shared.ClearEphemeralSession(normalizedId);
    }

    /// <summary>Migrates all persisted session files to <paramref name="targetMode"/> via <see cref="SessionCryptoService"/>.</summary>
    /// <param name="targetMode">Target encryption mode.</param>
    /// <param name="password">Password required when migrating to <see cref="SessionEncryptionMode.UserPassword"/> while locked.</param>
    /// <returns>The count of migrated session files.</returns>
    public Task<int> MigrateEncryptionMode(SessionEncryptionMode targetMode, string? password = null) =>
        SessionCryptoService.Shared.MigrateAllSessionsAsync(targetMode, password);

    int DeleteMatchingSessions(Func<SessionSummary, bool> predicate, string? keepSessionId)
    {
        int deleted = 0;
        foreach (SessionSummary summary in ListSummaries())
        {
            if (!predicate(summary)) continue;
            if (!string.IsNullOrWhiteSpace(keepSessionId) && string.Equals(summary.Id, keepSessionId, StringComparison.Ordinal)) continue;
            if (DeleteSession(summary.Id)) deleted++;
        }

        return deleted;
    }

    IEnumerable<HarnessSession> EnumerateUnlockedSessions()
    {
        foreach (HarnessSession ephemeral in _ephemeralSessions.Values) yield return ephemeral;
        if (!Directory.Exists(AppPaths.SessionsDirectory)) yield break;

        foreach (string filePath in Directory.EnumerateFiles(AppPaths.SessionsDirectory, "*" + SessionFileExtension))
        {
            if (TryReadDiskSession(filePath, Path.GetFileNameWithoutExtension(filePath), out _) is { } loaded) yield return loaded;
        }
    }

    bool DeleteSessionFileWithRetry(string filePath)
    {
        lock (_storeLock)
        {
            if (!File.Exists(filePath)) return false;
            for (int attempt = 1; attempt <= DeleteRetryAttempts; attempt++)
            {
                try
                {
                    File.Delete(filePath);
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == DeleteRetryAttempts)
                    {
                        Log($"[WARN] Could not delete session file '{Path.GetFileName(filePath)}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
                        return false;
                    }

                    Thread.Sleep(DeleteRetryDelayMs);
                }
            }
        }

        return false;
    }

    static SessionSummary? TryBuildDiskSummary(string filePath)
    {
        string sessionId = Path.GetFileNameWithoutExtension(filePath);
        if (TryReadDiskSession(filePath, sessionId, out bool isLocked) is { } session) return TranscriptSerializer.BuildSummary(session);
        return isLocked ? TranscriptSerializer.BuildLockedSummary(sessionId, File.GetLastWriteTimeUtc(filePath)) : null;
    }

    static HarnessSession? TryReadDiskSession(string filePath, string sessionId, out bool isLocked)
    {
        isLocked = false;
        string envelope;
        try
        {
            envelope = File.ReadAllText(filePath, Encoding.UTF8);
        }
        catch (IOException ex)
        {
            Log($"[WARN] Could not read session file '{sessionId}': {ex.Message}", isRun: IsLogEnabled);
            return null;
        }

        if (!SessionCryptoService.Shared.TryDecryptSessionBytes(envelope, out byte[] plainBytes, out isLocked))
        {
            if (!isLocked) Log($"[WARN] Skipping unreadable session file '{sessionId}'.", isRun: IsLogEnabled);
            return null;
        }

        try
        {
            return TranscriptSerializer.DeserializeSession(plainBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    static void FireBackgroundSessionCleanup(string sessionId) => _ = RunBackgroundSessionCleanupAsync(sessionId);

    static async Task RunBackgroundSessionCleanupAsync(string sessionId)
    {
        try
        {
            await PwshSessionManager.Shared.TerminateSessionAsync(sessionId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log($"[WARN] Background pwsh cleanup failed for session '{sessionId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }

        try
        {
            await AiStudioBrowserBridge.CloseSessionWindowAsync(sessionId).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log($"[WARN] Background browser cleanup failed for session '{sessionId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }
    }

    static string GetSessionFilePath(string sessionId) => Path.Combine(AppPaths.SessionsDirectory, sessionId + SessionFileExtension);
}
