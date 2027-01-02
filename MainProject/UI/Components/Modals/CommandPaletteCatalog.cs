using MyCoolHarness.MainProject.Constants.ThemeConstants;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.Services.Platform;
using MyCoolHarness.MainProject.Services.State;
using MyCoolHarness.MainProject.Services.Transcript;
using MyCoolHarness.MainProject.UI.Layout.Architecture;

namespace MyCoolHarness.MainProject.UI.Components.Modals;

/// <summary>Describes a single executable entry shown in the Command Palette modal.</summary>
/// <param name="Id">Stable command identifier.</param>
/// <param name="Icon">Short glyph displayed beside the command label.</param>
/// <param name="Label">Localized command title.</param>
/// <param name="Keywords">Additional search keywords.</param>
/// <param name="ClosesModal">Whether executing the command closes the modal afterwards.</param>
/// <param name="ExecuteAsync">Asynchronous action executed when triggered.</param>
internal sealed record PaletteCommandItem(
    string Id,
    string Icon,
    string Label,
    string Keywords,
    bool ClosesModal,
    Func<Task> ExecuteAsync);

/// <summary>Builds the catalog of instant workspace, session, theme, language, and provider commands.</summary>
static class CommandPaletteCatalog
{
    const bool IsLogEnabled = true;

    /// <summary>Creates the localized command catalog for the current workspace state.</summary>
    /// <returns>Ordered list of executable command palette entries.</returns>
    public static IReadOnlyList<PaletteCommandItem> BuildCommands() =>
    [
        new("new-chat", "＋", Strings.PaletteCmdNewChat, "session new create chat", true, static () =>
        {
            HarnessWorkspaceStore.Shared.CreateNewSession(isEphemeral: false);
            return Task.CompletedTask;
        }),
        new("new-ram-chat", "🛡", Strings.PaletteCmdNewRamChat, "ephemeral ram temporary incognito", true, static () =>
        {
            HarnessWorkspaceStore.Shared.CreateNewSession(isEphemeral: true);
            return Task.CompletedTask;
        }),
        new("fork-chat", "⑂", Strings.PaletteCmdForkChat, "fork branch duplicate clone", true, static async () =>
        {
            if (HarnessWorkspaceStore.Shared.ActiveSession is { } s)
            {
                await HarnessWorkspaceStore.Shared.ForkSessionAsync(s.Id);
            }
        }),
        new("compact-context", "🗜", Strings.PaletteCmdCompactContext, "compact trim summarize tokens", true, static () =>
        {
            _ = HarnessWorkspaceStore.Shared.CompactActiveSessionNow();
            return Task.CompletedTask;
        }),
        new("toggle-pin", "📌", Strings.PaletteCmdTogglePin, "pin unpin top sidebar", true, static () =>
        {
            if (HarnessWorkspaceStore.Shared.ActiveSession is { } s) HarnessWorkspaceStore.Shared.ToggleSessionPin(s.Id);
            return Task.CompletedTask;
        }),
        new("toggle-favorite", "★", Strings.PaletteCmdToggleFavorite, "favorite star bookmark", true, static () =>
        {
            if (HarnessWorkspaceStore.Shared.ActiveSession is { } s) HarnessWorkspaceStore.Shared.ToggleSessionFavorite(s.Id);
            return Task.CompletedTask;
        }),
        new("toggle-archive", "📦", Strings.PaletteCmdToggleArchive, "archive restore hide", true, static () =>
        {
            if (HarnessWorkspaceStore.Shared.ActiveSession is { } s) HarnessWorkspaceStore.Shared.ToggleSessionArchive(s.Id);
            return Task.CompletedTask;
        }),
        new("toggle-readonly", "🔒", Strings.PaletteCmdToggleReadOnly, "readonly lock protect", true, static () =>
        {
            if (HarnessWorkspaceStore.Shared.ActiveSession is { } s) HarnessWorkspaceStore.Shared.ToggleSessionReadOnly(s.Id);
            return Task.CompletedTask;
        }),
        new("promote-ram", "💾", Strings.PaletteCmdPromoteRam, "persist promote ephemeral save disk", true, static () =>
            HarnessWorkspaceStore.Shared.PromoteActiveEphemeralSessionAsync()),
        new("clean-empty", "🧹", Strings.PaletteCmdCleanEmpty, "clean delete empty sessions", true, static () =>
        {
            _ = HarnessWorkspaceStore.Shared.DeleteEmptySessions();
            return Task.CompletedTask;
        }),
        new("theme-dark", "🌙", Strings.PaletteCmdThemeDark, "theme dark obsidian appearance", true, static () => ApplyTheme(AppThemes.StudioObsidian)),
        new("theme-light", "☀", Strings.PaletteCmdThemeLight, "theme light alabaster appearance", true, static () => ApplyTheme(AppThemes.StudioAlabaster)),
        new("lang-tr", "🌐", Strings.PaletteCmdLangTr, "language turkish turkce tr", true, static () => ApplyLanguage("tr")),
        new("lang-en", "🌐", Strings.PaletteCmdLangEn, "language english ingilizce en", true, static () => ApplyLanguage("en")),
        new("provider-aistudio", "🤖", Strings.PaletteCmdProviderAiStudio, "provider ai studio web browser", true, static () => SwitchProvider(LlmProviderKind.AiStudioWeb)),
        new("provider-gemini", "✨", Strings.PaletteCmdProviderGeminiApi, "provider gemini api rest", true, static () => SwitchProvider(LlmProviderKind.GeminiApi)),
        new("provider-gguf", "🖥", Strings.PaletteCmdProviderLlamaCpp, "provider llama cpp local gguf", true, static () => SwitchProvider(LlmProviderKind.LlamaCpp)),
        new("open-rules", "📜", Strings.PaletteCmdOpenRules, "rules agents md modal", false, static () => OpenModal(WorkspaceModalKind.RulesAndSkills, 0)),
        new("open-skills", "🧩", Strings.PaletteCmdOpenSkills, "skills catalog slash", false, static () => OpenModal(WorkspaceModalKind.RulesAndSkills, 1)),
        new("open-tools", "🧰", Strings.PaletteCmdOpenTools, "tools manager permissions", false, static () => OpenModal(WorkspaceModalKind.ToolManager, 0)),
        new("open-processes", "⚙", Strings.PaletteCmdOpenProcesses, "process monitor llama pwsh", false, static () => OpenModal(WorkspaceModalKind.ProcessMonitor, 0)),
        new("open-templates", "📋", Strings.PaletteCmdOpenTemplates, "prompt templates library", false, static () => OpenModal(WorkspaceModalKind.PromptLibrary, 0)),
        new("copy-clean-md", "📤", Strings.PaletteCmdCopyCleanMd, "export copy clean markdown clipboard", true, static async () =>
        {
            if (HarnessWorkspaceStore.Shared.ActiveSession is not { } s) return;
            string md = SessionExportService.ExportToText(s, SessionExportFormat.CleanMarkdown);
            await DesktopWindowBridge.WriteClipboardTextAsync(md);
            HarnessWorkspaceStore.Shared.LastStatusBanner = Strings.ToolbarExportCopied;
            Log("[CommandPalette] Copied active session as CleanMarkdown.", isRun: IsLogEnabled);
        })
    ];

    static Task ApplyTheme(AppTheme theme)
    {
        ThemeManager.Apply(theme);
        Settings.ThemeName.Value = theme.Key;
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        Log($"[CommandPalette] Switched theme to '{theme.Key}'.", isRun: IsLogEnabled);
        return Task.CompletedTask;
    }

    static Task ApplyLanguage(string code)
    {
        _ = ApplicationServices.ChangeLanguage(code, persist: true);
        Log($"[CommandPalette] Switched language to '{code}'.", isRun: IsLogEnabled);
        return Task.CompletedTask;
    }

    static Task SwitchProvider(LlmProviderKind kind)
    {
        HarnessWorkspaceStore.Shared.SetProviderSelection(
            kind,
            HarnessWorkspaceStore.Shared.ActiveModelId,
            HarnessWorkspaceStore.Shared.ActiveThinkingLevel);
        Log($"[CommandPalette] Switched provider to '{kind}'.", isRun: IsLogEnabled);
        return Task.CompletedTask;
    }

    static Task OpenModal(WorkspaceModalKind kind, int subTab)
    {
        WorkspaceModalState.Shared.Open(kind, subTab);
        return Task.CompletedTask;
    }
}
