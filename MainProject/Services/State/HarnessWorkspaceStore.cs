using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Agent;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.State;

/// <summary>
/// Tracks active workspace directory, open session, catalog snapshots, provider selection, busy state, and status banner in response to <see cref="SettingsManager.SettingsSaved"/>.
/// </summary>
public sealed class HarnessWorkspaceStore
{
    const bool IsLogEnabled = true;

    /// <summary>Shared process-wide reactive workspace state store instance.</summary>
    public static readonly HarnessWorkspaceStore Shared = new();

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

    /// <summary>Gets or sets whether an agent turn or tool execution is actively running.</summary>
    public bool IsAgentBusy
    {
        get => _isAgentBusy;
        set
        {
            if (_isAgentBusy == value)
            {
                return;
            }

            _isAgentBusy = value;
            NotifyStateChanged();
        }
    }

    /// <summary>Gets or sets the latest user-visible status or diagnostic banner message.</summary>
    public string LastStatusBanner
    {
        get => _lastStatusBanner;
        set
        {
            string normalized = value ?? string.Empty;
            _lastStatusBannerIsCatalogDiagnostic = false;
            if (string.Equals(_lastStatusBanner, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _lastStatusBanner = normalized;
            NotifyStateChanged();
        }
    }

    /// <summary>Gets whether the password vault is currently unlocked in <see cref="SessionCryptoService.Shared"/>.</summary>
    public bool IsPasswordVaultUnlocked => SessionCryptoService.Shared.IsPasswordVaultUnlocked;

    /// <summary>
    /// Resolves a safe working directory, syncs provider preferences from <see cref="Settings"/>, loads sessions,
    /// refreshes rule and skill catalogs, and opens the latest unlocked session (or creates one if storage is empty and writable).
    /// </summary>
    public void Initialize()
    {
        CaptureObservedSettings();
        ActiveWorkingDirectory = AppPaths.ResolveDefaultWorkingDirectory(_lastObservedDefaultWorkingDirectory);
        ApplyProviderSettings(forceAll: true);

        RefreshCatalogsCore();

        SessionSummary? firstUnlocked = SessionSummaries.FirstOrDefault(static summary => !summary.IsLockedByPassword);
        if (firstUnlocked is not null)
        {
            ActiveSession = TranscriptStore.Shared.LoadSession(firstUnlocked.Id);
            if (ActiveSession is not null)
            {
                ApplySessionMetadata(ActiveSession);
                RefreshCatalogsCore();
            }
        }
        else if (SessionSummaries.Count == 0 && CanPersistNewSession())
        {
            ActiveSession = TranscriptStore.Shared.CreateSession(ActiveWorkingDirectory, ActiveProviderKind, ActiveModelId, ActiveThinkingLevel);
            SessionSummaries = TranscriptStore.Shared.ListSummaries();
        }
        else
        {
            ActiveSession = null;
        }

        Log($"[INFO] Workspace initialized at '{ActiveWorkingDirectory}' with {SessionSummaries.Count} session(s).", isRun: IsLogEnabled);
        NotifyStateChanged();
    }

    /// <summary>Rebuilds <see cref="RulesSnapshot"/>, <see cref="SkillsSnapshot"/>, and <see cref="SessionSummaries"/> and notifies subscribers.</summary>
    public void RefreshCatalogs()
    {
        RefreshCatalogsCore();
        NotifyStateChanged();
    }

    /// <summary>Rebuilds <see cref="SessionSummaries"/> from <see cref="TranscriptStore"/> and notifies subscribers.</summary>
    public void RefreshSessionSummaries()
    {
        SessionSummaries = TranscriptStore.Shared.ListSummaries();
        NotifyStateChanged();
    }

    /// <summary>Changes <see cref="ActiveWorkingDirectory"/> to an existing fully qualified directory, updates the active session, and refreshes catalogs.</summary>
    /// <param name="path">Target fully qualified workspace directory path.</param>
    public void SetWorkingDirectory(string? path)
    {
        if (!TryNormalizeExistingDirectory(path, out string normalized))
        {
            LastStatusBanner = "Selected workspace directory must be an existing fully qualified path.";
            Log($"[WARN] Rejected workspace directory '{path ?? string.Empty}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return;
        }

        ActiveWorkingDirectory = normalized;

        if (ActiveSession is not null)
        {
            ActiveSession.WorkingDirectory = normalized;
            _ = TrySaveActiveSession();
        }

        RefreshCatalogs();
        Log($"[INFO] Active working directory changed to '{normalized}'.", isRun: IsLogEnabled);
    }

    /// <summary>Loads and activates the session identified by <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>The loaded session, or null when missing, invalid, or password-locked.</returns>
    public HarnessSession? SelectSession(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            LastStatusBanner = "Unable to open session because the session identifier is empty.";
            return null;
        }

        HarnessSession? loaded = TranscriptStore.Shared.LoadSession(sessionId);
        if (loaded is null)
        {
            LastStatusBanner = "Unable to open session. Unlock the password vault if it is encrypted.";
            return null;
        }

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
        {
            ActiveWorkingDirectory = AppPaths.ResolveDefaultWorkingDirectory(Settings.DefaultWorkingDirectory.Value);
        }

        HarnessSession session = TranscriptStore.Shared.CreateSession(
            ActiveWorkingDirectory,
            ActiveProviderKind,
            ActiveModelId,
            ActiveThinkingLevel,
            isEphemeral);

        ActiveSession = session;
        RefreshCatalogs();
        return session;
    }

    /// <summary>Updates the selected provider, model, and reasoning level across workspace state, active session, and persisted settings.</summary>
    /// <param name="kind">Selected provider backend.</param>
    /// <param name="modelId">Selected model identifier.</param>
    /// <param name="thinking">Selected reasoning effort level.</param>
    public void SetProviderSelection(LlmProviderKind kind, string? modelId, ThinkingLevel thinking)
    {
        ActiveProviderKind = kind;
        ActiveModelId = string.IsNullOrWhiteSpace(modelId) ? AppConstants.DefaultModelId : modelId.Trim();
        ActiveThinkingLevel = thinking;

        Settings.ActiveProviderId.Value = kind.ToString();
        Settings.ActiveModelId.Value = ActiveModelId;
        Settings.ActiveThinkingLevel.Value = thinking.ToString();
        _lastObservedProviderId = Settings.ActiveProviderId.Value;
        _lastObservedModelId = Settings.ActiveModelId.Value;
        _lastObservedThinkingLevel = Settings.ActiveThinkingLevel.Value;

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
            if (TryNormalizeExistingDirectory(configuredDir, out string normalizedDir) &&
                !AppPaths.IsUnsafeDefaultWorkingDirectory(normalizedDir))
            {
                ActiveWorkingDirectory = normalizedDir;
                if (ActiveSession is not null)
                {
                    ActiveSession.WorkingDirectory = normalizedDir;
                    sessionChanged = true;
                }
            }
            else if (!string.IsNullOrWhiteSpace(configuredDir))
            {
                Log($"[WARN] Ignored unsafe, missing, or relative DefaultWorkingDirectory '{configuredDir}'.", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }

        if (ApplyProviderSettings(forceAll: false))
        {
            sessionChanged = true;
        }

        if (sessionChanged)
        {
            _ = TrySaveActiveSession();
        }

        RefreshCatalogsCore();
        NotifyStateChanged();
    }

    bool ApplyProviderSettings(bool forceAll)
    {
        bool sessionChanged = false;
        string configuredProviderId = Settings.ActiveProviderId.Value ?? string.Empty;
        if (forceAll || !string.Equals(configuredProviderId, _lastObservedProviderId, StringComparison.Ordinal))
        {
            _lastObservedProviderId = configuredProviderId;
            if (Enum.TryParse(configuredProviderId, ignoreCase: true, out LlmProviderKind provider))
            {
                ActiveProviderKind = provider;
                if (!forceAll && ActiveSession is not null && ActiveSession.ProviderKind != provider)
                {
                    ActiveSession.ProviderKind = provider;
                    sessionChanged = true;
                }
            }
            else if (!string.IsNullOrWhiteSpace(configuredProviderId))
            {
                Log($"[WARN] Ignored unknown ActiveProviderId '{configuredProviderId}'.", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }

        string configuredModelId = Settings.ActiveModelId.Value ?? string.Empty;
        if (forceAll || !string.Equals(configuredModelId, _lastObservedModelId, StringComparison.Ordinal))
        {
            _lastObservedModelId = configuredModelId;
            if (!string.IsNullOrWhiteSpace(configuredModelId))
            {
                string trimmedModel = configuredModelId.Trim();
                ActiveModelId = trimmedModel;
                if (!forceAll && ActiveSession is not null && !string.Equals(ActiveSession.ModelId, trimmedModel, StringComparison.Ordinal))
                {
                    ActiveSession.ModelId = trimmedModel;
                    sessionChanged = true;
                }
            }
        }

        string configuredThinking = Settings.ActiveThinkingLevel.Value ?? string.Empty;
        if (forceAll || !string.Equals(configuredThinking, _lastObservedThinkingLevel, StringComparison.Ordinal))
        {
            _lastObservedThinkingLevel = configuredThinking;
            if (Enum.TryParse(configuredThinking, ignoreCase: true, out ThinkingLevel thinking))
            {
                ActiveThinkingLevel = thinking;
                if (!forceAll && ActiveSession is not null && ActiveSession.ThinkingLevel != thinking)
                {
                    ActiveSession.ThinkingLevel = thinking;
                    sessionChanged = true;
                }
            }
            else if (!string.IsNullOrWhiteSpace(configuredThinking))
            {
                Log($"[WARN] Ignored unknown ActiveThinkingLevel '{configuredThinking}'.", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }

        return sessionChanged;
    }

    void RefreshCatalogsCore()
    {
        if (string.IsNullOrWhiteSpace(ActiveWorkingDirectory))
        {
            ActiveWorkingDirectory = AppPaths.ResolveDefaultWorkingDirectory(Settings.DefaultWorkingDirectory.Value);
        }

        RulesSnapshot = RuleCatalogService.Shared.BuildSnapshot(ActiveWorkingDirectory);
        SkillsSnapshot = SkillCatalogService.Shared.BuildSnapshot(ActiveWorkingDirectory);
        SessionSummaries = TranscriptStore.Shared.ListSummaries();
        UpdateCatalogDiagnosticBanner();
    }

    void UpdateCatalogDiagnosticBanner()
    {
        int ruleErrors = RuleCatalogService.Shared.LastReadErrors.Count;
        int skillWarnings = SkillCatalogService.Shared.LastWarnings.Count;
        if (ruleErrors == 0 && skillWarnings == 0)
        {
            if (_lastStatusBannerIsCatalogDiagnostic)
            {
                _lastStatusBanner = string.Empty;
                _lastStatusBannerIsCatalogDiagnostic = false;
            }

            return;
        }

        if (string.IsNullOrEmpty(_lastStatusBanner) || _lastStatusBannerIsCatalogDiagnostic)
        {
            _lastStatusBanner = $"Catalog warning: {ruleErrors} unreadable rule file(s), {skillWarnings} skill warning(s). Check diagnostic logs.";
            _lastStatusBannerIsCatalogDiagnostic = true;
        }
    }

    void ApplySessionMetadata(HarnessSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (TryNormalizeExistingDirectory(session.WorkingDirectory, out string normalizedDir))
        {
            ActiveWorkingDirectory = normalizedDir;
        }
        else if (!string.IsNullOrWhiteSpace(session.WorkingDirectory))
        {
            Log($"[WARN] Ignored invalid or relative session working directory '{session.WorkingDirectory}'.", LogLevel.Warning, isRun: IsLogEnabled);
        }

        ActiveProviderKind = session.ProviderKind;
        if (!string.IsNullOrWhiteSpace(session.ModelId))
        {
            ActiveModelId = session.ModelId;
        }

        ActiveThinkingLevel = session.ThinkingLevel;
    }

    bool TrySaveActiveSession()
    {
        if (ActiveSession is null)
        {
            return false;
        }

        try
        {
            TranscriptStore.Shared.SaveSession(ActiveSession);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            Log($"[WARN] Deferred session save while vault is locked: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            LastStatusBanner = ex.Message;
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"[ERROR] Failed saving active session '{ActiveSession.Id}': {ex.Message}", LogLevel.Error, isRun: IsLogEnabled);
            LastStatusBanner = $"Unable to save session: {ex.Message}";
            return false;
        }
    }

    static bool TryNormalizeExistingDirectory(string? rawPath, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return false;
        }

        string trimmed = rawPath.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            return false;
        }

        try
        {
            string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
            if (!Directory.Exists(fullPath))
            {
                return false;
            }

            normalizedPath = fullPath;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Log($"[WARN] Invalid directory path '{trimmed}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    static bool CanPersistNewSession() =>
        SessionCryptoService.Shared.ActiveMode == SessionEncryptionMode.WindowsDpapi ||
        SessionCryptoService.Shared.IsPasswordVaultUnlocked;
}
