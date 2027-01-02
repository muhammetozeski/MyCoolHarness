using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.Services.Agent;
using MyCoolHarness.MainProject.Services.Platform;
using MyCoolHarness.MainProject.Services.State;
using MyCoolHarness.MainProject.Services.Transcript;
using MyCoolHarness.MainProject.UI.Layout.Architecture;

namespace MyCoolHarness.MainProject.UI.Components.Composer;

/// <summary>Dispatches built-in composer slash commands that operate on workspace and session state.</summary>
static class ComposerSlashCommands
{
    const bool IsLogEnabled = true;

    /// <summary>Attempts to execute a built-in slash command matching <paramref name="prompt"/>.</summary>
    /// <param name="prompt">Trimmed prompt text submitted from the composer.</param>
    /// <param name="session">Currently active session, if any.</param>
    /// <returns>True when a built-in command matched and executed; otherwise false.</returns>
    public static async Task<bool> TryExecuteAsync(string prompt, HarnessSession? session)
    {
        if (string.IsNullOrWhiteSpace(prompt) || prompt[0] != '/')
        {
            return false;
        }

        string command = prompt.Trim().ToLowerInvariant();
        switch (command)
        {
            case "/new":
                HarnessWorkspaceStore.Shared.CreateNewSession(isEphemeral: false);
                Log("[ComposerSlash] Executed /new.", isRun: IsLogEnabled);
                return true;

            case "/ephemeral":
                HarnessWorkspaceStore.Shared.CreateNewSession(isEphemeral: true);
                Log("[ComposerSlash] Executed /ephemeral.", isRun: IsLogEnabled);
                return true;

            case "/fork":
                if (session is not null)
                {
                    await HarnessWorkspaceStore.Shared.ForkSessionAsync(session.Id);
                }

                return true;

            case "/compact":
                _ = HarnessWorkspaceStore.Shared.CompactActiveSessionNow();
                return true;

            case "/clear":
                if (session is not null)
                {
                    AgentLoopService.Shared.ClearTranscript(session);
                }

                return true;

            case "/pin":
                if (session is not null)
                {
                    HarnessWorkspaceStore.Shared.ToggleSessionPin(session.Id);
                }

                return true;

            case "/readonly":
                if (session is not null)
                {
                    HarnessWorkspaceStore.Shared.ToggleSessionReadOnly(session.Id);
                }

                return true;

            case "/export":
                if (session is not null)
                {
                    string clean = SessionExportService.ExportToText(session, SessionExportFormat.CleanMarkdown);
                    await DesktopWindowBridge.WriteClipboardTextAsync(clean);
                    HarnessWorkspaceStore.Shared.LastStatusBanner = Strings.ComposerSlashExportNotice;
                }

                return true;

            case "/templates":
                WorkspaceModalState.Shared.Open(WorkspaceModalKind.PromptLibrary, 0);
                return true;

            case "/palette":
                WorkspaceModalState.Shared.Open(WorkspaceModalKind.SessionInspector, 0);
                return true;

            case "/stats":
                WorkspaceModalState.Shared.Open(WorkspaceModalKind.SessionInspector, 2);
                return true;

            default:
                return false;
        }
    }
}
