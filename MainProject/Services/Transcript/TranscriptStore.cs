using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Tools;

namespace MyCoolHarness.MainProject.Services.Transcript;

/// <summary>
/// Manages encrypted <c>.mch</c> session transcripts on disk via <see cref="SessionCryptoService"/> while isolating ephemeral sessions strictly in RAM.
/// </summary>
public sealed class TranscriptStore
{
    const bool IsLogEnabled = true;
    const string SessionFileExtension = ".mch";
    const string DefaultSessionTitle = "New Session";

    /// <summary>Shared process-wide transcript store instance.</summary>
    public static readonly TranscriptStore Shared = new();

    readonly object _storeLock = new();
    readonly ConcurrentDictionary<string, HarnessSession> _ephemeralSessions = new(StringComparer.Ordinal);

    /// <summary>Lists all in-memory ephemeral sessions and persisted disk sessions, marking locked vaults without throwing.</summary>
    /// <returns>Summaries ordered newest-first by <see cref="SessionSummary.UpdatedAtUtc"/>.</returns>
    public IReadOnlyList<SessionSummary> ListSummaries()
    {
        List<SessionSummary> summaries = [];

        foreach (HarnessSession ephemeral in _ephemeralSessions.Values)
        {
            summaries.Add(TranscriptSerializer.BuildSummary(ephemeral));
        }

        if (Directory.Exists(AppPaths.SessionsDirectory))
        {
            foreach (string filePath in Directory.EnumerateFiles(AppPaths.SessionsDirectory, "*" + SessionFileExtension))
            {
                string sessionId = Path.GetFileNameWithoutExtension(filePath);
                string envelope;
                try
                {
                    envelope = File.ReadAllText(filePath, Encoding.UTF8);
                }
                catch (IOException ex)
                {
                    Log($"[WARN] Could not read session file '{sessionId}': {ex.Message}", isRun: IsLogEnabled);
                    continue;
                }

                if (!SessionCryptoService.Shared.TryDecryptSessionBytes(envelope, out byte[] plainBytes, out bool isLocked))
                {
                    if (isLocked)
                    {
                        summaries.Add(TranscriptSerializer.BuildLockedSummary(sessionId, File.GetLastWriteTimeUtc(filePath)));
                    }
                    else
                    {
                        Log($"[WARN] Skipping unreadable session file '{sessionId}'.", isRun: IsLogEnabled);
                    }

                    continue;
                }

                try
                {
                    HarnessSession? session = TranscriptSerializer.DeserializeSession(plainBytes);
                    if (session is not null)
                    {
                        summaries.Add(TranscriptSerializer.BuildSummary(session));
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(plainBytes);
                }
            }
        }

        return [.. summaries.OrderByDescending(static summary => summary.UpdatedAtUtc)];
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
        string workingDirectory,
        LlmProviderKind providerKind,
        string modelId,
        ThinkingLevel thinkingLevel = ThinkingLevel.High,
        bool isEphemeral = false,
        string? title = null)
    {
        using IDisposable? scope = isEphemeral ? BeginEphemeralScope() : null;
        string resolvedDirectory = string.IsNullOrWhiteSpace(workingDirectory)
            ? AppPaths.ResolveDefaultWorkingDirectory()
            : workingDirectory;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        HarnessSession session = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Title = string.IsNullOrWhiteSpace(title) ? DefaultSessionTitle : title.Trim(),
            WorkingDirectory = resolvedDirectory,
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
        if (!TranscriptSerializer.IsSafeSessionId(sessionId))
        {
            return null;
        }

        string normalizedId = sessionId.Trim();
        if (_ephemeralSessions.TryGetValue(normalizedId, out HarnessSession? ephemeral))
        {
            return ephemeral;
        }

        string filePath = GetSessionFilePath(normalizedId);
        if (!File.Exists(filePath))
        {
            return null;
        }

        string envelope = File.ReadAllText(filePath, Encoding.UTF8);
        if (!SessionCryptoService.Shared.TryDecryptSessionBytes(envelope, out byte[] plainBytes, out bool isLocked))
        {
            Log($"[WARN] Could not load session '{normalizedId}' (locked={isLocked}).", isRun: IsLogEnabled);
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
                string targetPath = GetSessionFilePath(safeId);
                SessionCryptoService.WriteTextAtomic(targetPath, encryptedEnvelope);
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
        if (string.IsNullOrWhiteSpace(title))
        {
            return false;
        }

        HarnessSession? session = LoadSession(sessionId);
        if (session is null)
        {
            return false;
        }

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
        HarnessSession? session = LoadSession(sessionId);
        if (session is null)
        {
            return false;
        }

        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        session.AiStudioPromptUrl = string.IsNullOrWhiteSpace(url) ? null : url.Trim();
        SaveSession(session);
        return true;
    }

    /// <summary>Drops an ephemeral session and all of its ephemeral RAM attachments.</summary>
    /// <param name="sessionId">Target ephemeral session identifier.</param>
    public void ClearEphemeralSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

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

    static string GetSessionFilePath(string sessionId) =>
        Path.Combine(AppPaths.SessionsDirectory, sessionId + SessionFileExtension);
}
