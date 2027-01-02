using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Agent;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.State;

/// <summary>
/// Tracks active workspace directory, open session, catalog snapshots, provider selection, busy state,
/// composer drafts, prompt history, session lifecycle actions, and status banner in response to <see cref="SettingsManager.SettingsSaved"/>.
/// </summary>
public sealed class HarnessWorkspaceStore
{
    const bool IsLogEnabled = true;
    const int MaxSentPromptHistory = 50;

    /// <summary>Shared process-wide reactive workspace state store instance.</summary>
    public static readonly HarnessWorkspaceStore Shared = new();

    readonly Dictionary<string, string> _sessionDrafts = new(StringComparer.Ordinal);
    readonly List<string> _sentPromptHistory = [];

    bool _isAgentBusy;
    bool _lastStatusBannerIsCatalogDiagnostic;
    string _lastStatusBanner = string.Empty;
    string _lastObservedDefaultWorkingDirectory = string.Empty;
    string _lastObservedProviderId = string.Empty;
    string _lastObservedModelId = string.Empty;
    string _lastObservedThinkingLevel = string.Empty;

    /// <summary>Subscribes to <see cref="SettingsManager.SettingsSaved"/> and records initial observed settings values.</summary>
    public HarnessWorkspaceStore()
    {
        CaptureObservedSettings();
        SettingsManager.SettingsSaved += HandleSettingsSaved;
    }

    /// <summary>Raised whenever workspace directory, active session, catalogs, provider selection, busy state, or status banner changes.</summary>
    public event Action? StateChanged;
    /// <summary>Gets the active workspace root directory.</summary>
    public string ActiveWorkingDirectory { get; private set; } = string.Empty;
    /// <summary>Gets the currently open chat session, or null when no unlocked session is active.</summary>
    public HarnessSession? ActiveSession { get; private set; }
    /// <summary>Gets the ordered summary list of ephemeral and persisted sessions.</summary>
    public IReadOnlyList<SessionSummary> SessionSummaries { get; private set; } = [];
    /// <summary>Gets recently sent unique user prompts ordered newest-first (up to 50 entries).</summary>
    public IReadOnlyList<string> SentPromptHistory => _sentPromptHistory;
    /// <summary>Gets the latest rule catalog snapshot for <see cref="ActiveWorkingDirectory"/>.</summary>
    public RuleCatalogSnapshot RulesSnapshot { get; private set; } = new(string.Empty, [], 0, 0);
    /// <summary>Gets the latest skill catalog snapshot for <see cref="ActiveWorkingDirectory"/>.</summary>
    public SkillCatalogSnapshot SkillsSnapshot { get; private set; } = new([], [], 0, []);
    /// <summary>Gets the selected LLM provider backend.</summary>
    public LlmProviderKind ActiveProviderKind { get; private set; } = LlmProviderKind.AiStudioWeb;
    /// <summary>Gets the selected model identifier.</summary>
    public string ActiveModelId { get; private set; } = AppConstants.DefaultModelId;
    /// <summary>Gets the selected reasoning effort level.</summary>
    public ThinkingLevel ActiveThinkingLevel { get; private set; } = ThinkingLevel.High;
    /// <summary>Gets whether the password vault is currently unlocked in <see cref="SessionCryptoService.Shared"/>.</summary>
    public bool IsPasswordVaultUnlocked => SessionCryptoService.Shared.IsPasswordVaultUnlocked;

    /// <summary>Gets or sets whether an agent turn or tool execution is actively running.</summary>
    public bool IsAgentBusy
    {
        get => _isAgentBusy;
        set { if (_isAgentBusy == value) return; _isAgentBusy = value; NotifyStateChanged(); }
    }

    /// <summary>Gets or sets the latest user-visible status or diagnostic banner message.</summary>
    public string LastStatusBanner
    {
        get => _lastStatusBanner;
        set
        {
            string normalized = value ?? string.Empty;
            _lastStatusBannerIsCatalogDiagnostic = false;
            if (string.Equals(_lastStatusBanner, normalized, StringComparison.Ordinal)) return;
            _lastStatusBanner = normalized;
            NotifyStateChanged();
        }
    }

    /// <summary>Resolves a safe working directory, syncs provider preferences, loads sessions, refreshes catalogs, and opens the latest unlocked session.</summary>
    public void Initialize()
    {
        CaptureObservedSettings();
        ActiveWorkingDirectory = AppPaths.ResolveDefaultWorkingDirectory(_lastObservedDefaultWorkingDirectory);
        ApplyProviderSettings(forceAll: true);
        RefreshCatalogsCore();

        SessionSummary? firstUnlocked = SessionSummaries.FirstOrDefault(static s => !s.IsLockedByPassword && !s.IsArchived)
            ?? SessionSummaries.FirstOrDefault(static s => !s.IsLockedByPassword);

        if (firstUnlocked is not null && TranscriptStore.Shared.LoadSession(firstUnlocked.Id) is { } loaded)
        {
            ActiveSession = loaded; ApplySessionMetadata(loaded); RefreshCatalogsCore();
        }
        else if (SessionSummaries.Count == 0 && CanPersistNewSession())
        {
            ActiveSession = TranscriptStore.Shared.CreateSession(ActiveWorkingDirectory, ActiveProviderKind, ActiveModelId, ActiveThinkingLevel);
            SessionSummaries = TranscriptStore.Shared.ListSummaries();
        }
        else ActiveSession = null;

        Log($"[INFO] Workspace initialized at '{ActiveWorkingDirectory}' with {SessionSummaries.Count} session(s).", isRun: IsLogEnabled);
        NotifyStateChanged();
    }

    /// <summary>Rebuilds <see cref="RulesSnapshot"/>, <see cref="SkillsSnapshot"/>, and <see cref="SessionSummaries"/> and notifies subscribers.</summary>
    public void RefreshCatalogs() { RefreshCatalogsCore(); NotifyStateChanged(); }
    /// <summary>Rebuilds <see cref="SessionSummaries"/> from <see cref="TranscriptStore"/> and notifies subscribers.</summary>
    public void RefreshSessionSummaries() { SessionSummaries = TranscriptStore.Shared.ListSummaries(); NotifyStateChanged(); }

    /// <summary>Changes <see cref="ActiveWorkingDirectory"/> to an existing fully qualified directory, updates the active session, and refreshes catalogs.</summary>
    /// <param name="path">Target fully qualified workspace directory path.</param>
    public void SetWorkingDirectory(string? path)
    {
        if (!TranscriptSerializer.TryNormalizeExistingDirectory(path, out string normalized))
        {
            LastStatusBanner = "Selected workspace directory must be an existing fully qualified path.";
            Log($"[WARN] Rejected workspace directory '{path ?? string.Empty}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        ActiveWorkingDirectory = normalized;
        if (ActiveSession is not null) { ActiveSession.WorkingDirectory = normalized; _ = TrySaveActiveSession(); }
        RefreshCatalogs();
        Log($"[INFO] Active working directory changed to '{normalized}'.", isRun: IsLogEnabled);
    }

    /// <summary>Loads and activates the session identified by <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>The loaded session, or null when missing, invalid, or password-locked.</returns>
    public HarnessSession? SelectSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) { LastStatusBanner = "Unable to open session because the session identifier is empty."; return null; }
        HarnessSession? loaded = TranscriptStore.Shared.LoadSession(sessionId);
        if (loaded is null) { LastStatusBanner = "Unable to open session. Unlock the password vault if it is encrypted."; return null; }
        ActiveSession = loaded;
        ApplySessionMetadata(loaded);
        RefreshCatalogs();
        return loaded;
    }

    /// <summary>Creates a new persistent or ephemeral RAM-only session using the current workspace and provider selection.</summary>
    /// <param name="isEphemeral">When true, creates a zero-disk-trace RAM session.</param>
    /// <returns>The newly created session.</returns>
    public HarnessSession CreateNewSession(bool isEphemeral = false)
    {
        if (string.IsNullOrWhiteSpace(ActiveWorkingDirectory))
            ActiveWorkingDirectory = AppPaths.ResolveDefaultWorkingDirectory(Settings.DefaultWorkingDirectory.Value);
        ActiveSession = TranscriptStore.Shared.CreateSession(ActiveWorkingDirectory, ActiveProviderKind, ActiveModelId, ActiveThinkingLevel, isEphemeral);
        RefreshCatalogs();
        return ActiveSession;
    }

    /// <summary>Deletes a session and switches <see cref="ActiveSession"/> to the next unlocked non-archived session (or creates a fresh one).</summary>
    /// <param name="sessionId">Target session identifier to delete.</param>
    /// <returns>True when the session was deleted; otherwise false.</returns>
    public bool DeleteSession(string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return false;
        string trimmedId = sessionId.Trim();
        bool wasActive = ActiveSession is not null && string.Equals(ActiveSession.Id, trimmedId, StringComparison.Ordinal);
        bool deleted = TranscriptStore.Shared.DeleteSession(trimmedId);
        _sessionDrafts.Remove(trimmedId);
        SessionSummaries = TranscriptStore.Shared.ListSummaries();
        if (wasActive) ActivateNextAvailableSession();
        NotifyStateChanged();
        return deleted;
    }

    /// <summary>Deletes unlocked empty sessions (excluding active, pinned, favorited, or read-only sessions).</summary>
    /// <returns>Count of deleted empty sessions.</returns>
    public int DeleteEmptySessions()
    {
        int deleted = TranscriptStore.Shared.DeleteEmptySessions(ActiveSession?.Id);
        RefreshSessionSummaries();
        if (deleted > 0) LastStatusBanner = $"Deleted {deleted} empty session(s).";
        return deleted;
    }

    /// <summary>Deletes unlocked, non-readonly archived sessions (excluding the active session).</summary>
    /// <returns>Count of deleted archived sessions.</returns>
    public int DeleteArchivedSessions()
    {
        int deleted = TranscriptStore.Shared.DeleteArchivedSessions(ActiveSession?.Id);
        RefreshSessionSummaries();
        if (deleted > 0) LastStatusBanner = $"Deleted {deleted} archived session(s).";
        return deleted;
    }

    /// <summary>Forks or duplicates <paramref name="sourceSessionId"/> and activates the newly created branch.</summary>
    /// <param name="sourceSessionId">Source session identifier.</param>
    /// <param name="upToMessageId">Optional inclusive message identifier where the fork ends.</param>
    /// <param name="customTitle">Optional title override for the forked session.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The activated forked session, or null when forking failed.</returns>
    public async Task<HarnessSession?> ForkSessionAsync(string sourceSessionId, string? upToMessageId = null, string? customTitle = null, CancellationToken ct = default)
    {
        if (await TranscriptStore.Shared.ForkSessionAsync(sourceSessionId, upToMessageId, customTitle, ct).ConfigureAwait(false) is not { } forked) return null;
        ActiveSession = forked;
        ApplySessionMetadata(forked);
        RefreshCatalogs();
        return forked;
    }

    /// <summary>Promotes the active ephemeral RAM session to persistent encrypted disk storage.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The promoted persistent session, or null when inactive, already persistent, or vault-locked.</returns>
    public async Task<HarnessSession?> PromoteActiveEphemeralSessionAsync(CancellationToken ct = default)
    {
        if (ActiveSession is null || !ActiveSession.IsEphemeral) return null;
        try
        {
            if (await TranscriptStore.Shared.ConvertEphemeralToPersistentAsync(ActiveSession.Id, ct).ConfigureAwait(false) is not { } promoted) return null;
            ActiveSession = promoted;
            RefreshSessionSummaries();
            LastStatusBanner = "Promoted ephemeral session to persistent encrypted storage.";
            return promoted;
        }
        catch (InvalidOperationException ex) { LastStatusBanner = ex.Message; return null; }
    }

    /// <summary>Toggles <see cref="HarnessSession.IsPinned"/> on <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>True when updated; otherwise false.</returns>
    public bool ToggleSessionPin(string sessionId) => ToggleSessionFlag(sessionId, static s => s.IsPinned, static (id, v) => TranscriptStore.Shared.UpdateSessionFlags(id, isPinned: v), static (s, v) => s.IsPinned = v);
    /// <summary>Toggles <see cref="HarnessSession.IsFavorite"/> on <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>True when updated; otherwise false.</returns>
    public bool ToggleSessionFavorite(string sessionId) => ToggleSessionFlag(sessionId, static s => s.IsFavorite, static (id, v) => TranscriptStore.Shared.UpdateSessionFlags(id, isFavorite: v), static (s, v) => s.IsFavorite = v);
    /// <summary>Toggles <see cref="HarnessSession.IsArchived"/> on <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>True when updated; otherwise false.</returns>
    public bool ToggleSessionArchive(string sessionId) => ToggleSessionFlag(sessionId, static s => s.IsArchived, static (id, v) => TranscriptStore.Shared.UpdateSessionFlags(id, isArchived: v), static (s, v) => s.IsArchived = v);
    /// <summary>Toggles <see cref="HarnessSession.IsReadOnly"/> on <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>True when updated; otherwise false.</returns>
    public bool ToggleSessionReadOnly(string sessionId) => ToggleSessionFlag(sessionId, static s => s.IsReadOnly, static (id, v) => TranscriptStore.Shared.UpdateSessionFlags(id, isReadOnly: v), static (s, v) => s.IsReadOnly = v);

    /// <summary>Updates scratchpad notes, custom system prompt override, and optional tags on <see cref="ActiveSession"/>.</summary>
    /// <param name="notes">Replacement session notes.</param>
    /// <param name="customSystemPrompt">Replacement per-session custom system prompt override.</param>
    /// <param name="tags">Optional replacement session tags.</param>
    /// <returns>True when the active session was updated; otherwise false.</returns>
    public bool UpdateActiveSessionNotesAndPrompt(string notes, string customSystemPrompt, IEnumerable<string>? tags = null)
    {
        if (ActiveSession is null) return false;
        ActiveSession.SessionNotes = notes ?? string.Empty;
        ActiveSession.CustomSystemPromptOverride = customSystemPrompt ?? string.Empty;
        if (tags is not null) ActiveSession.Tags = TranscriptSerializer.NormalizeTags(tags);
        bool saved = TrySaveActiveSession();
        RefreshSessionSummaries();
        return saved;
    }

    /// <summary>Runs immediate context compaction on <see cref="ActiveSession"/>, saves it, and reports token reduction.</summary>
    /// <param name="keepRecentMessages">Minimum number of trailing messages preserved verbatim.</param>
    /// <returns>Compaction status, token counts before and after compaction, and count of folded messages.</returns>
    public (bool Compacted, int BeforeTokens, int AfterTokens, int FoldedCount) CompactActiveSessionNow(int keepRecentMessages = 4)
    {
        if (ActiveSession is null) return (false, 0, 0, 0);
        if (ActiveSession.IsReadOnly) { LastStatusBanner = "Session is locked as read-only."; return (false, 0, 0, 0); }

        (bool compacted, int before, int after, int folded) = ContextCompactor.CompactNow(ActiveSession, keepRecentMessages);
        if (compacted)
        {
            _ = TrySaveActiveSession();
            RefreshSessionSummaries();
            LastStatusBanner = $"Compacted {folded} message(s): ~{before} -> ~{after} tokens.";
        }
        else LastStatusBanner = "Transcript is already compact.";
        return (compacted, before, after, folded);
    }

    /// <summary>Stores or clears the unsent composer draft text associated with <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="draft">Draft text to retain in memory.</param>
    public void SetSessionDraft(string? sessionId, string? draft)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        string key = sessionId.Trim();
        if (string.IsNullOrEmpty(draft)) _sessionDrafts.Remove(key);
        else _sessionDrafts[key] = draft;
    }

    /// <summary>Retrieves the saved unsent composer draft for <paramref name="sessionId"/>, or an empty string if none exists.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>Saved draft text or empty string.</returns>
    public string GetSessionDraft(string? sessionId) =>
        !string.IsNullOrWhiteSpace(sessionId) && _sessionDrafts.TryGetValue(sessionId.Trim(), out string? draft) ? draft : string.Empty;

    /// <summary>Records a non-empty submitted prompt at the front of <see cref="SentPromptHistory"/>, deduplicating and bounding to 50 entries.</summary>
    /// <param name="prompt">Submitted prompt text.</param>
    public void RecordSentPrompt(string? prompt)
    {
        string trimmed = (prompt ?? string.Empty).Trim();
        if (trimmed.Length == 0) return;
        _sentPromptHistory.RemoveAll(existing => string.Equals(existing, trimmed, StringComparison.Ordinal));
        _sentPromptHistory.Insert(0, trimmed);
        if (_sentPromptHistory.Count > MaxSentPromptHistory) _sentPromptHistory.RemoveRange(MaxSentPromptHistory, _sentPromptHistory.Count - MaxSentPromptHistory);
    }

    /// <summary>Filters, searches, and sorts <see cref="SessionSummaries"/> for sidebar presentation.</summary>
    /// <param name="filter">Category filter applied to sessions.</param>
    /// <param name="sort">Sort order applied after filtering.</param>
    /// <param name="searchQuery">Optional full-text query matching metadata and transcript content.</param>
    /// <param name="currentWorkspaceOnly">When true, restricts results to <see cref="ActiveWorkingDirectory"/>.</param>
    /// <returns>Ordered matching session summaries.</returns>
    public IReadOnlyList<SessionSummary> GetFilteredSummaries(SessionFilterKind filter, SessionSortOrder sort, string? searchQuery, bool currentWorkspaceOnly = false)
    {
        string? needle = string.IsNullOrWhiteSpace(searchQuery) ? null : searchQuery.Trim();
        HashSet<string>? matchedIds = null;
        if (needle is not null)
        {
            IReadOnlyList<SessionSearchHit> hits = TranscriptStore.Shared.SearchSessions(needle);
            matchedIds = [.. hits.Select(static hit => hit.SessionId)];
        }

        string? wsFilter = currentWorkspaceOnly && !string.IsNullOrWhiteSpace(ActiveWorkingDirectory)
            ? Path.TrimEndingDirectorySeparator(ActiveWorkingDirectory)
            : null;
        return TranscriptSerializer.FilterAndSortSummaries(SessionSummaries, filter, sort, matchedIds, needle, wsFilter);
    }

    /// <summary>Returns aggregate turn, tool, token, context utilization, and latency metrics for <see cref="ActiveSession"/>.</summary>
    /// <returns>Computed <see cref="SessionStatisticsSnapshot"/>.</returns>
    public SessionStatisticsSnapshot GetActiveSessionStatistics() =>
        SessionExportService.BuildStatistics(ActiveSession, Settings.MaxContextTokens.Value);

    /// <summary>Exports <see cref="ActiveSession"/> atomically to <paramref name="destinationPath"/> in the requested format.</summary>
    /// <param name="destinationPath">Destination output file path.</param>
    /// <param name="format">Requested export format.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Operation result containing the written path, or a failure if no active session exists.</returns>
    public Task<OperationResult<string>> ExportActiveSessionToFileAsync(string destinationPath, SessionExportFormat format, CancellationToken ct = default) =>
        ActiveSession is null
            ? Task.FromResult(new OperationResult<string>(OperationStatus.Failed, null, new InvalidOperationException("No active session to export.")))
            : SessionExportService.ExportToFileAsync(ActiveSession, destinationPath, format, ct);

    /// <summary>Imports a JSON or Markdown transcript file, activates the resulting session, and refreshes workspace catalogs.</summary>
    /// <param name="sourcePath">Source file path to import.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Operation result holding the imported session.</returns>
    public async Task<OperationResult<HarnessSession>> ImportSessionFromFileAsync(string sourcePath, CancellationToken ct = default)
    {
        OperationResult<HarnessSession> result = await SessionExportService.ImportFromFileAsync(sourcePath, ct).ConfigureAwait(false);
        if (result.Succeeded && result.Value is not null)
        {
            ActiveSession = result.Value;
            ApplySessionMetadata(result.Value);
            RefreshCatalogs();
        }
        else if (result.Error is not null) LastStatusBanner = result.Error.Message;
        return result;
    }

    /// <summary>Returns all built-in and custom prompt templates from <see cref="PromptTemplateService.Shared"/>.</summary>
    /// <returns>Available prompt template items.</returns>
    public static IReadOnlyList<PromptTemplateItem> GetPromptTemplates() => PromptTemplateService.Shared.GetAllTemplates();

    /// <summary>Updates the selected provider, model, and reasoning level across workspace state, active session, and persisted settings.</summary>
    /// <param name="kind">Selected provider backend.</param>
    /// <param name="modelId">Selected model identifier.</param>
    /// <param name="thinking">Selected reasoning effort level.</param>
    public void SetProviderSelection(LlmProviderKind kind, string? modelId, ThinkingLevel thinking)
    {
        ActiveProviderKind = kind;
        ActiveModelId = string.IsNullOrWhiteSpace(modelId) ? AppConstants.DefaultModelId : modelId.Trim();
        ActiveThinkingLevel = thinking;
        Settings.ActiveProviderId.Value = _lastObservedProviderId = kind.ToString();
        Settings.ActiveModelId.Value = _lastObservedModelId = ActiveModelId;
        Settings.ActiveThinkingLevel.Value = _lastObservedThinkingLevel = thinking.ToString();

        if (ActiveSession is not null)
        {
            ActiveSession.ProviderKind = ActiveProviderKind;
            ActiveSession.ModelId = ActiveModelId;
            ActiveSession.ThinkingLevel = ActiveThinkingLevel;
            _ = TrySaveActiveSession();
        }

        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    /// <summary>Raises <see cref="StateChanged"/> to trigger UI re-rendering.</summary>
    public void NotifyStateChanged() => StateChanged?.Invoke();

    bool ToggleSessionFlag(string sessionId, Func<HarnessSession, bool> getter, Func<string, bool, bool> updater, Action<HarnessSession, bool> activeSetter)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || TranscriptStore.Shared.LoadSession(sessionId) is not { } session) return false;
        bool nextValue = !getter(session);
        if (!updater(session.Id, nextValue)) return false;
        if (ActiveSession is not null && string.Equals(ActiveSession.Id, session.Id, StringComparison.Ordinal)) activeSetter(ActiveSession, nextValue);
        RefreshSessionSummaries();
        return true;
    }

    void ActivateNextAvailableSession()
    {
        SessionSummary? next = SessionSummaries.FirstOrDefault(static s => !s.IsLockedByPassword && !s.IsArchived)
            ?? SessionSummaries.FirstOrDefault(static s => !s.IsLockedByPassword);

        if (next is not null && TranscriptStore.Shared.LoadSession(next.Id) is { } loaded)
        {
            ActiveSession = loaded;
            ApplySessionMetadata(loaded);
            RefreshCatalogsCore();
            return;
        }

        ActiveSession = CanPersistNewSession()
            ? TranscriptStore.Shared.CreateSession(ActiveWorkingDirectory, ActiveProviderKind, ActiveModelId, ActiveThinkingLevel)
            : null;
        RefreshCatalogsCore();
    }

    void CaptureObservedSettings()
    {
        _lastObservedDefaultWorkingDirectory = Settings.DefaultWorkingDirectory.Value ?? string.Empty;
        _lastObservedProviderId = Settings.ActiveProviderId.Value ?? string.Empty;
        _lastObservedModelId = Settings.ActiveModelId.Value ?? string.Empty;
        _lastObservedThinkingLevel = Settings.ActiveThinkingLevel.Value ?? string.Empty;
    }

    void HandleSettingsSaved()
    {
        bool sessionChanged = false;
        string configuredDir = Settings.DefaultWorkingDirectory.Value ?? string.Empty;
        if (!string.Equals(configuredDir, _lastObservedDefaultWorkingDirectory, StringComparison.Ordinal))
        {
            _lastObservedDefaultWorkingDirectory = configuredDir;
            if (TranscriptSerializer.TryNormalizeExistingDirectory(configuredDir, out string normalizedDir) && !AppPaths.IsUnsafeDefaultWorkingDirectory(normalizedDir))
            {
                ActiveWorkingDirectory = normalizedDir;
                if (ActiveSession is not null) { ActiveSession.WorkingDirectory = normalizedDir; sessionChanged = true; }
            }
            else if (!string.IsNullOrWhiteSpace(configuredDir))
                Log($"[WARN] Ignored unsafe, missing, or relative DefaultWorkingDirectory '{configuredDir}'.", LogLevel.Warning, isRun: IsLogEnabled);
        }

        if (ApplyProviderSettings(forceAll: false)) sessionChanged = true;
        if (sessionChanged) _ = TrySaveActiveSession();
        RefreshCatalogsCore();
        NotifyStateChanged();
    }

    bool ApplyProviderSettings(bool forceAll)
    {
        bool changed = false;
        string pVal = Settings.ActiveProviderId.Value ?? string.Empty;
        if (forceAll || !string.Equals(pVal, _lastObservedProviderId, StringComparison.Ordinal))
        {
            _lastObservedProviderId = pVal;
            if (Enum.TryParse(pVal, ignoreCase: true, out LlmProviderKind provider))
            {
                ActiveProviderKind = provider;
                if (!forceAll && ActiveSession is not null && ActiveSession.ProviderKind != provider) { ActiveSession.ProviderKind = provider; changed = true; }
            }
            else if (!string.IsNullOrWhiteSpace(pVal)) Log($"[WARN] Ignored unknown ActiveProviderId '{pVal}'.", LogLevel.Warning, isRun: IsLogEnabled);
        }

        string mVal = Settings.ActiveModelId.Value ?? string.Empty;
        if (forceAll || !string.Equals(mVal, _lastObservedModelId, StringComparison.Ordinal))
        {
            _lastObservedModelId = mVal;
            if (!string.IsNullOrWhiteSpace(mVal))
            {
                ActiveModelId = mVal.Trim();
                if (!forceAll && ActiveSession is not null && !string.Equals(ActiveSession.ModelId, ActiveModelId, StringComparison.Ordinal)) { ActiveSession.ModelId = ActiveModelId; changed = true; }
            }
        }

        string tVal = Settings.ActiveThinkingLevel.Value ?? string.Empty;
        if (forceAll || !string.Equals(tVal, _lastObservedThinkingLevel, StringComparison.Ordinal))
        {
            _lastObservedThinkingLevel = tVal;
            if (Enum.TryParse(tVal, ignoreCase: true, out ThinkingLevel thinking))
            {
                ActiveThinkingLevel = thinking;
                if (!forceAll && ActiveSession is not null && ActiveSession.ThinkingLevel != thinking) { ActiveSession.ThinkingLevel = thinking; changed = true; }
            }
            else if (!string.IsNullOrWhiteSpace(tVal)) Log($"[WARN] Ignored unknown ActiveThinkingLevel '{tVal}'.", LogLevel.Warning, isRun: IsLogEnabled);
        }

        return changed;
    }

    void RefreshCatalogsCore()
    {
        if (string.IsNullOrWhiteSpace(ActiveWorkingDirectory)) ActiveWorkingDirectory = AppPaths.ResolveDefaultWorkingDirectory(Settings.DefaultWorkingDirectory.Value);
        RulesSnapshot = RuleCatalogService.Shared.BuildSnapshot(ActiveWorkingDirectory);
        SkillsSnapshot = SkillCatalogService.Shared.BuildSnapshot(ActiveWorkingDirectory);
        SessionSummaries = TranscriptStore.Shared.ListSummaries();
        int ruleErrors = RuleCatalogService.Shared.LastReadErrors.Count;
        int skillWarnings = SkillCatalogService.Shared.LastWarnings.Count;
        if (ruleErrors == 0 && skillWarnings == 0)
        {
            if (_lastStatusBannerIsCatalogDiagnostic) { _lastStatusBanner = string.Empty; _lastStatusBannerIsCatalogDiagnostic = false; }
        }
        else if (string.IsNullOrEmpty(_lastStatusBanner) || _lastStatusBannerIsCatalogDiagnostic)
        {
            _lastStatusBanner = $"Catalog warning: {ruleErrors} unreadable rule file(s), {skillWarnings} skill warning(s). Check diagnostic logs.";
            _lastStatusBannerIsCatalogDiagnostic = true;
        }
    }

    void ApplySessionMetadata(HarnessSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (TranscriptSerializer.TryNormalizeExistingDirectory(session.WorkingDirectory, out string normalizedDir)) ActiveWorkingDirectory = normalizedDir;
        else if (!string.IsNullOrWhiteSpace(session.WorkingDirectory)) Log($"[WARN] Ignored invalid or relative session working directory '{session.WorkingDirectory}'.", LogLevel.Warning, isRun: IsLogEnabled);
        ActiveProviderKind = session.ProviderKind;
        if (!string.IsNullOrWhiteSpace(session.ModelId)) ActiveModelId = session.ModelId;
        ActiveThinkingLevel = session.ThinkingLevel;
    }

    bool TrySaveActiveSession()
    {
        if (ActiveSession is null) return false;
        try { TranscriptStore.Shared.SaveSession(ActiveSession); return true; }
        catch (InvalidOperationException ex) { Log($"[WARN] Deferred session save while vault is locked: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); LastStatusBanner = ex.Message; return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log($"[ERROR] Failed saving active session '{ActiveSession.Id}': {ex.Message}", LogLevel.Error, isRun: IsLogEnabled); LastStatusBanner = $"Unable to save session: {ex.Message}"; return false; }
    }

    static bool CanPersistNewSession() =>
        SessionCryptoService.Shared.ActiveMode == SessionEncryptionMode.WindowsDpapi ||
        SessionCryptoService.Shared.IsPasswordVaultUnlocked;
}
