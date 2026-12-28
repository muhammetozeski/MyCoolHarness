using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Agent;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.State;

/// <summary>
/// Central reactive workspace state container synchronized with <see cref="SettingsManager.SettingsSaved"/>, catalogs, and session persistence.
/// </summary>
public sealed class HarnessWorkspaceStore
{
    const bool IsLogEnabled = true;

    /// <summary>Shared process-wide reactive workspace state store instance.</summary>
    public static readonly HarnessWorkspaceStore Shared = new();

    bool _isAgentBusy;
    string _lastStatusBanner = string.Empty;
    string _lastObservedDefaultWorkingDirectory = string.Empty;

    /// <summary>Subscribes to <see cref="SettingsManager.SettingsSaved"/> so rule, skill, and provider snapshots stay live.</summary>
    public HarnessWorkspaceStore()
    {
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
        _lastObservedDefaultWorkingDirectory = Settings.DefaultWorkingDirectory.Value ?? string.Empty;
        ActiveWorkingDirectory = AppPaths.ResolveDefaultWorkingDirectory(_lastObservedDefaultWorkingDirectory);
        SyncProviderFromSettings();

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

    /// <summary>Changes <see cref="ActiveWorkingDirectory"/> to an existing directory, updates the active session, and refreshes catalogs.</summary>
    /// <param name="path">Target workspace directory path.</param>
    public void SetWorkingDirectory(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            LastStatusBanner = "Selected workspace directory does not exist.";
            return;
        }

        string normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        ActiveWorkingDirectory = normalized;

        if (ActiveSession is not null)
        {
            ActiveSession.WorkingDirectory = normalized;
            TrySaveActiveSession();
        }

        RefreshCatalogs();
        Log($"[INFO] Active working directory changed to '{normalized}'.", isRun: IsLogEnabled);
    }

    /// <summary>Loads and activates the session identified by <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <returns>The loaded session, or null when missing or password-locked.</returns>
    public HarnessSession? SelectSession(string sessionId)
    {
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
    public void SetProviderSelection(LlmProviderKind kind, string modelId, ThinkingLevel thinking)
    {
        ActiveProviderKind = kind;
        ActiveModelId = string.IsNullOrWhiteSpace(modelId) ? AppConstants.DefaultModelId : modelId.Trim();
        ActiveThinkingLevel = thinking;

        Settings.ActiveProviderId.Value = kind.ToString();
        Settings.ActiveModelId.Value = ActiveModelId;
        Settings.ActiveThinkingLevel.Value = thinking.ToString();

        if (ActiveSession is not null)
        {
            ActiveSession.ProviderKind = ActiveProviderKind;
            ActiveSession.ModelId = ActiveModelId;
            ActiveSession.ThinkingLevel = ActiveThinkingLevel;
            TrySaveActiveSession();
        }

        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    /// <summary>Raises <see cref="StateChanged"/> to trigger UI re-rendering.</summary>
    public void NotifyStateChanged() => StateChanged?.Invoke();

    void HandleSettingsSaved()
    {
        string configuredDir = Settings.DefaultWorkingDirectory.Value ?? string.Empty;
        if (!string.Equals(configuredDir, _lastObservedDefaultWorkingDirectory, StringComparison.Ordinal))
        {
            _lastObservedDefaultWorkingDirectory = configuredDir;
            if (!AppPaths.IsUnsafeDefaultWorkingDirectory(configuredDir) && Directory.Exists(configuredDir))
            {
                ActiveWorkingDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredDir));
            }
        }

        SyncProviderFromSettings();
        RefreshCatalogsCore();
        NotifyStateChanged();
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
    }

    void SyncProviderFromSettings()
    {
        if (Enum.TryParse(Settings.ActiveProviderId.Value, ignoreCase: true, out LlmProviderKind provider))
        {
            ActiveProviderKind = provider;
        }

        if (!string.IsNullOrWhiteSpace(Settings.ActiveModelId.Value))
        {
            ActiveModelId = Settings.ActiveModelId.Value.Trim();
        }

        if (Enum.TryParse(Settings.ActiveThinkingLevel.Value, ignoreCase: true, out ThinkingLevel thinking))
        {
            ActiveThinkingLevel = thinking;
        }
    }

    void ApplySessionMetadata(HarnessSession session)
    {
        if (!string.IsNullOrWhiteSpace(session.WorkingDirectory) && Directory.Exists(session.WorkingDirectory))
        {
            ActiveWorkingDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(session.WorkingDirectory));
        }

        ActiveProviderKind = session.ProviderKind;
        if (!string.IsNullOrWhiteSpace(session.ModelId))
        {
            ActiveModelId = session.ModelId;
        }

        ActiveThinkingLevel = session.ThinkingLevel;
    }

    void TrySaveActiveSession()
    {
        if (ActiveSession is null)
        {
            return;
        }

        try
        {
            TranscriptStore.Shared.SaveSession(ActiveSession);
        }
        catch (InvalidOperationException ex)
        {
            Log($"[WARN] Deferred session save while vault is locked: {ex.Message}", isRun: IsLogEnabled);
            LastStatusBanner = ex.Message;
        }
    }

    static bool CanPersistNewSession() =>
        SessionCryptoService.Shared.ActiveMode == SessionEncryptionMode.WindowsDpapi ||
        SessionCryptoService.Shared.IsPasswordVaultUnlocked;
}
