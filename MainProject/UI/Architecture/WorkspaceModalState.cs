namespace MyCoolHarness.MainProject.UI.Layout.Architecture;

/// <summary>Identifies which workspace studio modal is currently open.</summary>
public enum WorkspaceModalKind
{
    /// <summary>No modal is open.</summary>
    None,
    /// <summary>Rules, skill catalog, and system prompt preview modal.</summary>
    RulesAndSkills,
    /// <summary>Application, provider, local GGUF, privacy, and window settings modal.</summary>
    Settings,
    /// <summary>Tool permissions and policy manager modal.</summary>
    ToolManager,
    /// <summary>Tracked child processes and server status monitor modal.</summary>
    ProcessMonitor,
    /// <summary>Session encryption password vault unlock and setup modal.</summary>
    PasswordVault
}

/// <summary>Shared reactive state tracking the active workspace modal and its selected sub-tab index.</summary>
public sealed class WorkspaceModalState
{
    const bool IsLogEnabled = true;

    /// <summary>Shared singleton modal state instance.</summary>
    public static readonly WorkspaceModalState Shared = new();

    /// <summary>Gets the currently displayed workspace modal kind.</summary>
    public WorkspaceModalKind ActiveModal { get; private set; } = WorkspaceModalKind.None;

    /// <summary>Gets the zero-based sub-tab index selected inside the active modal.</summary>
    public int ActiveModalSubTab { get; private set; }

    /// <summary>Raised whenever <see cref="ActiveModal"/> or <see cref="ActiveModalSubTab"/> changes.</summary>
    public event Action? Changed;

    /// <summary>Opens the specified modal at the requested sub-tab index.</summary>
    /// <param name="kind">Modal to display.</param>
    /// <param name="subTab">Zero-based sub-tab index within the modal.</param>
    public void Open(WorkspaceModalKind kind, int subTab = 0)
    {
        int normalizedTab = Math.Max(0, subTab);
        if (ActiveModal == kind && ActiveModalSubTab == normalizedTab)
        {
            return;
        }

        ActiveModal = kind;
        ActiveModalSubTab = normalizedTab;
        Log($"Workspace modal opened: {kind} (subTab={normalizedTab}).", isRun: IsLogEnabled);
        Changed?.Invoke();
    }

    /// <summary>Closes the active modal and resets the selected sub-tab index to zero.</summary>
    public void Close()
    {
        if (ActiveModal == WorkspaceModalKind.None && ActiveModalSubTab == 0)
        {
            return;
        }

        Log($"Workspace modal closed: {ActiveModal}.", isRun: IsLogEnabled);
        ActiveModal = WorkspaceModalKind.None;
        ActiveModalSubTab = 0;
        Changed?.Invoke();
    }
}
