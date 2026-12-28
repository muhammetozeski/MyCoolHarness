using System.Diagnostics;
using MyCoolHarness.MainProject.Constants.ThemeConstants;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Infrastructure;
using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.Services.Agent;
using MyCoolHarness.MainProject.Services.State;
using MyCoolHarness.MainProject.Services.Tools;
using MyCoolHarness.MainProject.Services.Transcript;
using MyCoolHarness.MainProject.UI.Elements.Core;
using MyCoolHarness.MainProject.zTests;

namespace MyCoolHarness.Verification;

/// <summary>Runs feature and regression tests for rules, store isolation, skills, window layering, checkpoints, and persistent pwsh.</summary>
static class FeatureAndRegressionTests
{
    const string TempRoot = @"C:\C\MyCoolHarnessBuildTemp\RuntimeTests";
    const string WindowA = "CompactionTestWindowA";
    const string WindowB = "CompactionTestWindowB";
    const string WindowC = "CompactionTestWindowC";

    static int _compactionEvents;

    /// <summary>Executes all six feature and regression checks sequentially in an isolated temp folder.</summary>
    /// <returns>Summary containing pass/fail counts and per-test output lines.</returns>
    public static async Task<RuntimeTestSummary> RunAllAsync()
    {
        string testDir = Path.Combine(TempRoot, "Feature_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);

        (string Name, Func<Task> Body)[] tests =
        [
            ("MultiAgentsMdReactiveAndRelativePathTest", () => Task.Run(() => TestMultiAgentsMd(testDir))),
            ("WorkspaceStoreActiveSessionIsolationTest", () => Task.Run(() => TestWorkspaceStoreIsolation(testDir))),
            ("SkillCatalogFolderAndIndividualExclusionTest", () => Task.Run(() => TestSkillCatalogExclusion(testDir))),
            ("WindowLayerManagerCompactionTest", () => Task.Run(TestWindowLayerCompaction)),
            ("FileCheckpointAtomicRevertTest", () => TestFileCheckpointRevertAsync(testDir)),
            ("PwshPersistentCdAndZeroOrphansTest", () => TestPwshPersistentCdAndOrphansAsync(testDir)),
            ("ApplicationServicesStartupAppliesThemeTest", () => Task.Run(TestApplicationServicesStartupAppliesTheme)),
            ("EphemeralCheckpointRevertZeroDiskLogTest", () => TestEphemeralCheckpointRevertZeroDiskLogAsync(testDir)),
            ("ResilienceMaxDelayPreservesRateLimitDelayTest", () => Task.Run(TestResilienceMaxDelay))
        ];

        return await ExecuteSuiteAsync(tests);
    }

    /// <summary>Executes a named list of asynchronous verification tests and formats their summary.</summary>
    /// <param name="tests">Ordered test names and bodies to run.</param>
    /// <returns>Aggregated pass/fail counts and formatted lines.</returns>
    internal static async Task<RuntimeTestSummary> ExecuteSuiteAsync((string Name, Func<Task> Body)[] tests)
    {
        int passed = 0;
        int failed = 0;
        List<string> lines = [];

        foreach ((string name, Func<Task> body) in tests)
        {
            try
            {
                await body();
                passed++;
                lines.Add($"  [PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                lines.Add($"  [FAIL] {name}: {ex.Message}");
            }
        }

        return new RuntimeTestSummary(passed, failed, lines);
    }

    /// <summary>Throws an <see cref="InvalidOperationException"/> when <paramref name="condition"/> is false.</summary>
    /// <param name="condition">Boolean invariant expected to hold.</param>
    /// <param name="message">Failure diagnostic message.</param>
    internal static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    static void TestMultiAgentsMd(string testDir)
    {
        string wsDir = Path.Combine(testDir, "MultiAgentsWorkspace");
        string emptyWsDir = Path.Combine(testDir, "EmptyWorkspace");
        string subDir = Path.Combine(wsDir, "sub");
        string extDirA = Path.Combine(testDir, "RuleExtA");
        string extDirB = Path.Combine(testDir, "RuleExtB");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(emptyWsDir);
        Directory.CreateDirectory(extDirA);
        Directory.CreateDirectory(extDirB);

        string relFile = Path.Combine(subDir, "AGENTS.md");
        string absFileA = Path.Combine(extDirA, "AGENTS.md");
        string absFileB = Path.Combine(extDirB, "AGENTS.md");
        File.WriteAllText(relFile, "MARKER_RULE_RELATIVE_CONTENT");
        File.WriteAllText(absFileA, "MARKER_RULE_EXT_A_CONTENT");
        File.WriteAllText(absFileB, "MARKER_RULE_EXT_B_CONTENT");

        try
        {
            ResetRuleSettings();
            LocManager.Init("tr");
            HarnessWorkspaceStore.Shared.SetWorkingDirectory(wsDir);

            RuleCatalogService.Shared.AddRuleFiles(["sub/AGENTS.md", absFileA, absFileB], wsDir);
            RuleCatalogSnapshot snapshot = HarnessWorkspaceStore.Shared.RulesSnapshot;
            Assert(snapshot.ActiveEnabledCount == 3, $"Expected 3 active AGENTS.md rules (actual={snapshot.ActiveEnabledCount}).");
            Assert(string.Format(Strings.AgentsMdActiveBadge, 3) == "3 AGENTS.md aktif", "Turkish active badge mismatch.");

            CompiledSystemPrompt compiled = SystemPromptBuilder.Compile(new SystemPromptInput(wsDir, snapshot, [], [], string.Empty));
            Assert(compiled.FullText.Contains("MARKER_RULE_RELATIVE_CONTENT", StringComparison.Ordinal), "Compiled prompt missing relative AGENTS.md.");
            Assert(compiled.FullText.Contains("MARKER_RULE_EXT_A_CONTENT", StringComparison.Ordinal), "Compiled prompt missing external rule A.");
            Assert(compiled.FullText.Contains("MARKER_RULE_EXT_B_CONTENT", StringComparison.Ordinal), "Compiled prompt missing external rule B.");

            RuleCatalogService.Shared.SetRuleEnabled("sub/AGENTS.md", false, wsDir);
            Assert(HarnessWorkspaceStore.Shared.RulesSnapshot.ActiveEnabledCount == 2,
                $"Expected reactive drop to 2 active rules (actual={HarnessWorkspaceStore.Shared.RulesSnapshot.ActiveEnabledCount}).");

            RuleCatalogService.Shared.SetRuleEnabled(absFileA, false, wsDir);
            RuleCatalogService.Shared.SetRuleEnabled(absFileB, false, wsDir);
            HarnessWorkspaceStore.Shared.SetWorkingDirectory(emptyWsDir);
            Assert(HarnessWorkspaceStore.Shared.RulesSnapshot.ActiveEnabledCount == 0, "Expected 0 active rules in empty workspace.");
            Assert(Strings.AgentsMdNoneBadge == "AGENTS.md yok", "Turkish none badge mismatch.");
        }
        finally
        {
            ResetRuleSettings();
        }
    }

    static void TestWorkspaceStoreIsolation(string testDir)
    {
        string wsDir = Path.Combine(testDir, "IsolationWorkspace");
        string ruleFile = Path.Combine(testDir, "IsolationRule", "AGENTS.md");
        Directory.CreateDirectory(wsDir);
        string? ruleParent = Path.GetDirectoryName(ruleFile);
        if (ruleParent is not null)
        {
            Directory.CreateDirectory(ruleParent);
        }

        File.WriteAllText(ruleFile, "ISOLATION_RULE_MARKER");

        try
        {
            ResetRuleSettings();
            Settings.ActiveProviderId.Value = nameof(LlmProviderKind.AiStudioWeb);
            Settings.ActiveModelId.Value = "gemini-3-flash-preview";
            Settings.ActiveThinkingLevel.Value = nameof(ThinkingLevel.Low);
            SettingsManager.SaveSettings(AppPaths.ConfigFilePath);

            HarnessWorkspaceStore.Shared.Initialize();
            HarnessWorkspaceStore.Shared.SetWorkingDirectory(wsDir);
            HarnessSession session = HarnessWorkspaceStore.Shared.CreateNewSession(isEphemeral: true);
            HarnessWorkspaceStore.Shared.SetProviderSelection(LlmProviderKind.GeminiApi, "gemini-4-carbon", ThinkingLevel.XHigh);

            RuleCatalogService.Shared.AddRuleFiles([ruleFile], wsDir);
            RuleCatalogService.Shared.SetRuleEnabled(ruleFile, false, wsDir);
            RuleCatalogService.Shared.SetRuleEnabled(ruleFile, true, wsDir);

            Assert(HarnessWorkspaceStore.Shared.ActiveProviderKind == LlmProviderKind.GeminiApi,
                $"Expected ActiveProviderKind GeminiApi (actual={HarnessWorkspaceStore.Shared.ActiveProviderKind}).");
            Assert(HarnessWorkspaceStore.Shared.ActiveModelId == "gemini-4-carbon",
                $"Expected ActiveModelId gemini-4-carbon (actual={HarnessWorkspaceStore.Shared.ActiveModelId}).");
            Assert(HarnessWorkspaceStore.Shared.ActiveSession is { ProviderKind: LlmProviderKind.GeminiApi, ModelId: "gemini-4-carbon" },
                "Active session provider/model was overwritten by unrelated rule settings save.");

            Settings.ActiveProviderId.Value = nameof(LlmProviderKind.AiStudioWeb);
            Settings.ActiveModelId.Value = "gemini-3-flash-preview";
            SettingsManager.SaveSettings(AppPaths.ConfigFilePath);

            session.ProviderKind = LlmProviderKind.GeminiApi;
            session.ModelId = "gemini-4-carbon";
            HarnessWorkspaceStore.Shared.SelectSession(session.Id);
            RuleCatalogService.Shared.SetRuleEnabled(ruleFile, false, wsDir);

            Assert(HarnessWorkspaceStore.Shared.ActiveProviderKind == LlmProviderKind.GeminiApi,
                "Selected session provider was overwritten when toggling unrelated AGENTS.md.");
            Assert(HarnessWorkspaceStore.Shared.ActiveModelId == "gemini-4-carbon",
                "Selected session model was overwritten when toggling unrelated AGENTS.md.");
        }
        finally
        {
            ResetRuleSettings();
        }
    }

    static void TestSkillCatalogExclusion(string testDir)
    {
        string wsDir = Path.Combine(testDir, "SkillWorkspace");
        string skillsRoot = Path.Combine(testDir, "TestSkills");
        string skillADir = Path.Combine(skillsRoot, "SkillAlpha");
        string skillBDir = Path.Combine(skillsRoot, "DislananBeceri");
        Directory.CreateDirectory(wsDir);
        Directory.CreateDirectory(skillADir);
        Directory.CreateDirectory(skillBDir);

        string skillAPath = Path.Combine(skillADir, "SKILL.md");
        string skillBPath = Path.Combine(skillBDir, "SKILL.md");
        string singlePath = Path.Combine(skillsRoot, "SingleSkill.md");
        File.WriteAllText(skillAPath, "---\nname: SkillAlpha\ndescription: Alpha test skill\n---\n\nAlpha body.\n");
        File.WriteAllText(skillBPath, "---\nname: DislananBeceri\ndescription: Excluded test skill\n---\n\nExcluded body.\n");
        File.WriteAllText(singlePath, "# Single Skill\nSingle file instruction.\n");

        try
        {
            ResetSkillSettings();
            HarnessWorkspaceStore.Shared.SetWorkingDirectory(wsDir);
            SkillCatalogService.Shared.AddSkillDirectory(skillsRoot, wsDir);

            SkillCatalogSnapshot initial = SkillCatalogService.Shared.BuildSnapshot(wsDir);
            Assert(initial.AllSkills.Count == 3 && initial.ActiveSkills.Count == 3 && initial.ExcludedCount == 0,
                $"Expected 3/3 active skills initially (all={initial.AllSkills.Count}, active={initial.ActiveSkills.Count}, excluded={initial.ExcludedCount}).");

            SkillCatalogService.Shared.SetSkillExcluded(skillBPath, true, wsDir);
            SkillCatalogSnapshot afterSingleExclude = SkillCatalogService.Shared.BuildSnapshot(wsDir);
            Assert(afterSingleExclude.AllSkills.Count == 3 && afterSingleExclude.ExcludedCount == 1 && afterSingleExclude.ActiveSkills.Count == 2,
                $"Single skill exclusion counts mismatch (all={afterSingleExclude.AllSkills.Count}, active={afterSingleExclude.ActiveSkills.Count}, excluded={afterSingleExclude.ExcludedCount}).");
            Assert(SkillCatalogService.ExtractInvokedSkills("/DislananBeceri", afterSingleExclude.ActiveSkills).Count == 0,
                "Excluded skill must not be returned by ExtractInvokedSkills.");

            SkillCatalogService.Shared.SetSkillExcluded(skillBPath, false, wsDir);
            SkillCatalogSnapshot afterRestore = SkillCatalogService.Shared.BuildSnapshot(wsDir);
            Assert(afterRestore.ActiveSkills.Count == 3 && afterRestore.ExcludedCount == 0, "Re-included skill must restore 3 active skills.");
            Assert(SkillCatalogService.ExtractInvokedSkills("/DislananBeceri", afterRestore.ActiveSkills).Count == 1,
                "Re-included skill must resolve via /DislananBeceri.");

            SkillCatalogService.Shared.SetDirectorySkillsExcluded(skillsRoot, true, wsDir);
            SkillCatalogSnapshot afterDirExclude = SkillCatalogService.Shared.BuildSnapshot(wsDir);
            Assert(afterDirExclude.AllSkills.Count == 3 && afterDirExclude.ActiveSkills.Count == 0 && afterDirExclude.ExcludedCount == 3,
                "Directory exclusion must exclude all 3 skills.");

            SkillCatalogService.Shared.SetDirectorySkillsExcluded(skillsRoot, false, wsDir);
            SkillCatalogSnapshot afterDirRestore = SkillCatalogService.Shared.BuildSnapshot(wsDir);
            Assert(afterDirRestore.ActiveSkills.Count == 3 && afterDirRestore.ExcludedCount == 0,
                "Directory re-inclusion must restore all 3 skills.");
        }
        finally
        {
            ResetSkillSettings();
        }
    }

    static void TestWindowLayerCompaction()
    {
        Action handler = static () => Interlocked.Increment(ref _compactionEvents);
        WindowLayerManager.LayersCompacted += handler;
        try
        {
            VerifyBandCompaction(isModal: false, AppMeasures.ZLayer.BaseWindowMax);
            VerifyBandCompaction(isModal: true, AppMeasures.ZLayer.ModalPopover - 1);
        }
        finally
        {
            WindowLayerManager.LayersCompacted -= handler;
            WindowLayerManager.UnregisterWindow(WindowA);
            WindowLayerManager.UnregisterWindow(WindowB);
            WindowLayerManager.UnregisterWindow(WindowC);
        }
    }

    static void VerifyBandCompaction(bool isModal, int maxZ)
    {
        WindowLayerManager.UnregisterWindow(WindowA);
        WindowLayerManager.UnregisterWindow(WindowB);
        WindowLayerManager.UnregisterWindow(WindowC);

        WindowLayerManager.RegisterWindow(WindowA, isModal);
        WindowLayerManager.RegisterWindow(WindowB, isModal);
        WindowLayerManager.RegisterWindow(WindowC, isModal);

        WindowLayerManager.BringToFront(WindowA, isModal);
        WindowLayerManager.BringToFront(WindowB, isModal);
        WindowLayerManager.BringToFront(WindowC, isModal);

        while (WindowLayerManager.GetTopZIndex(isModal) < maxZ)
        {
            WindowLayerManager.BringToFront(WindowC, isModal);
        }

        Interlocked.Exchange(ref _compactionEvents, 0);
        int promotedA = WindowLayerManager.BringToFront(WindowA, isModal);
        int count = Volatile.Read(ref _compactionEvents);

        int zA = WindowLayerManager.GetZIndex(WindowA);
        int zB = WindowLayerManager.GetZIndex(WindowB);
        int zC = WindowLayerManager.GetZIndex(WindowC);

        Assert(count >= 1, $"LayersCompacted must fire on ceiling (isModal={isModal}, count={count}).");
        Assert(zB < zC, $"Relative order B < C must survive compaction (isModal={isModal}, zB={zB}, zC={zC}).");
        Assert(zA == promotedA && zA > zB && zA > zC && zA <= maxZ,
            $"Promoted window A must strictly outrank B and C within ceiling (isModal={isModal}, zA={zA}, zB={zB}, zC={zC}, maxZ={maxZ}).");
    }

    static async Task TestFileCheckpointRevertAsync(string testDir)
    {
        string targetPath = Path.Combine(testDir, "CheckpointSample.txt");
        const string originalText = "header\r\nTARGET_TOKEN_ALPHA\r\nfooter\r\n";
        File.WriteAllText(targetPath, originalText);
        byte[] originalBytes = File.ReadAllBytes(targetPath);

        string sessionId = "checkpoint-test-" + Guid.NewGuid().ToString("N");
        ToolExecutionContext context = new(sessionId, testDir, IsEphemeral: false, CancellationToken.None);

        ToolExecutionResult editResult = await FileSystemTools.EditFileAsync(
            targetPath,
            "TARGET_TOKEN_ALPHA",
            "MODIFIED_TOKEN_BETA",
            replaceAll: false,
            context);
        Assert(editResult.Succeeded, $"EditFileAsync failed: {editResult.ErrorMessage}");
        Assert(!string.IsNullOrWhiteSpace(editResult.CheckpointId), "EditFileAsync must return a CheckpointId.");
        Assert(editResult.DiffBefore == "TARGET_TOKEN_ALPHA" && editResult.DiffAfter == "MODIFIED_TOKEN_BETA", "EditFileAsync diff mismatch.");
        Assert(File.ReadAllText(targetPath).Contains("MODIFIED_TOKEN_BETA", StringComparison.Ordinal), "Edited file must contain replacement text.");

        string checkpointId = editResult.CheckpointId ?? string.Empty;
        ToolExecutionResult revertResult = await FileCheckpointService.Shared.RevertCheckpointAsync(checkpointId);
        Assert(revertResult.Succeeded, $"RevertCheckpointAsync failed: {revertResult.ErrorMessage}");

        byte[] revertedBytes = File.ReadAllBytes(targetPath);
        Assert(revertedBytes.AsSpan().SequenceEqual(originalBytes), "Reverted file must match original bytes identically.");
    }

    static async Task TestPwshPersistentCdAndOrphansAsync(string testDir)
    {
        string subDir = Path.Combine(testDir, "NestedShellDir");
        Directory.CreateDirectory(subDir);
        string sessionId = "pwsh-test-" + Guid.NewGuid().ToString("N");
        int trackedPid = 0;

        try
        {
            string escapedSub = subDir.Replace("'", "''");
            ToolExecutionResult turn1 = await PwshSessionManager.Shared.ExecuteAsync(
                sessionId,
                $"Set-Location -LiteralPath '{escapedSub}'",
                testDir,
                forceWorkingDirectory: true,
                isEphemeral: true,
                timeoutSeconds: 30);
            Assert(turn1.Succeeded, $"Turn 1 Set-Location failed: {turn1.ErrorMessage}");

            TrackedProcessInfo? info = PwshSessionManager.Shared.GetTrackedProcesses()
                .FirstOrDefault(proc => string.Equals(proc.SessionId, sessionId, StringComparison.Ordinal));
            Assert(info is not null && info.Pid > 0, "Persistent pwsh process must appear in GetTrackedProcesses.");
            trackedPid = info?.Pid ?? 0;
            Assert(IsProcessAlive(trackedPid), $"Tracked pwsh PID {trackedPid} must be alive after Turn 1.");

            ToolExecutionResult turn2 = await PwshSessionManager.Shared.ExecuteAsync(
                sessionId,
                "(Get-Location).Path",
                testDir,
                forceWorkingDirectory: false,
                isEphemeral: true,
                timeoutSeconds: 30);
            Assert(turn2.Succeeded, $"Turn 2 Get-Location failed: {turn2.ErrorMessage}");

            string normalizedExpected = Path.TrimEndingDirectorySeparator(Path.GetFullPath(subDir));
            Assert(turn2.Output.Contains(normalizedExpected, StringComparison.OrdinalIgnoreCase),
                $"Turn 2 must preserve working directory '{normalizedExpected}' (output={turn2.Output}).");
        }
        finally
        {
            await PwshSessionManager.Shared.TerminateSessionAsync(sessionId);
            await PwshSessionManager.Shared.TerminateAllAsync();
        }

        Assert(PwshSessionManager.Shared.GetTrackedProcesses().Count == 0, "Tracked process list must be empty after TerminateAllAsync.");
        Assert(trackedPid > 0 && !IsProcessAlive(trackedPid), $"PID {trackedPid} must be stopped with zero orphan processes.");
    }

    static bool IsProcessAlive(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    static void ResetRuleSettings()
    {
        Settings.RuleFilePaths.Value = string.Empty;
        Settings.DisabledRuleFilePaths.Value = string.Empty;
        Settings.AutoLoadWorkspaceAgentsMd.Value = true;
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    static void ResetSkillSettings()
    {
        Settings.SkillDirectories.Value = string.Empty;
        Settings.DirectSkillFilePaths.Value = string.Empty;
        Settings.ExcludedSkillPaths.Value = string.Empty;
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    static void TestApplicationServicesStartupAppliesTheme()
    {
        AppTheme originalTheme = ThemeManager.Current;
        string originalThemeName = Settings.ThemeName.Value;
        string originalConfig = File.Exists(AppPaths.ConfigFilePath) ? File.ReadAllText(AppPaths.ConfigFilePath) : string.Empty;
        try
        {
            Directory.CreateDirectory(AppPaths.UserData);
            LocManager.Init(Settings.Language.Value);
            Settings.ThemeName.Value = AppThemes.StudioAlabaster.Key;
            SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
            ThemeManager.Apply(AppThemes.StudioObsidian);
            Assert(ThemeManager.Current == AppThemes.StudioObsidian, "Precondition theme must be StudioObsidian.");

            OperationResult<bool> init = ApplicationServices.Initialize();
            Assert(init.Succeeded, $"ApplicationServices.Initialize failed: {init.Error?.Message}");
            Assert(ThemeManager.Current == AppThemes.StudioAlabaster,
                $"Expected StudioAlabaster after Initialize (actual={ThemeManager.Current.Key}).");
        }
        finally
        {
            Settings.ThemeName.Value = originalThemeName;
            ThemeManager.Apply(originalTheme);
            if (originalConfig.Length > 0) File.WriteAllText(AppPaths.ConfigFilePath, originalConfig);
        }
    }

    static async Task TestEphemeralCheckpointRevertZeroDiskLogAsync(string testDir)
    {
        string targetPath = Path.Combine(testDir, "EphemeralRevertTarget.txt");
        File.WriteAllText(targetPath, "ORIG_BYTES_EPHEMERAL");
        string sessionId = "ephemeral-revert-" + Guid.NewGuid().ToString("N");
        string logPath = Logger.LogFileName;

        await Task.Delay(150);
        long logBytesBefore = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;

        FileCheckpointRecord ckpt = await FileCheckpointService.Shared.CaptureAsync(sessionId, targetPath, isEphemeral: true);
        File.WriteAllText(targetPath, "MODIFIED_BYTES");
        (_, string? outputRef, _, bool truncated) = ToolOutputGuard.Shared.GuardOutput(sessionId, "ReadFile", new string('Q', 14_000), isEphemeral: true);
        Assert(truncated && outputRef is not null, "Oversized ephemeral tool output must truncate and return a ref.");

        ToolExecutionResult revert = await FileCheckpointService.Shared.RevertCheckpointAsync(ckpt.CheckpointId);
        await Task.Delay(150);

        Assert(revert.Succeeded, $"Ephemeral RevertCheckpointAsync failed: {revert.ErrorMessage}");
        Assert(File.ReadAllText(targetPath) == "ORIG_BYTES_EPHEMERAL", "Ephemeral revert did not restore original bytes.");
        long logBytesAfter = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
        Assert(logBytesAfter == logBytesBefore, $"Ephemeral capture/revert wrote disk log bytes (before={logBytesBefore}, after={logBytesAfter}).");
        Assert(!Logger.GetAllLogsText().Contains(ckpt.CheckpointId, StringComparison.Ordinal),
            "Ephemeral checkpoint id leaked to Logger memory buffer.");

        TranscriptStore.Shared.ClearEphemeralSession(sessionId);
        Assert(FileCheckpointService.Shared.GetRecord(ckpt.CheckpointId) is null,
            "TranscriptStore.ClearEphemeralSession must clear FileCheckpointService RAM records.");
        Assert(!ToolOutputGuard.Shared.ReadOutput(outputRef ?? string.Empty).Succeeded,
            "TranscriptStore.ClearEphemeralSession must clear ToolOutputGuard RAM outputs.");
    }

    static void TestResilienceMaxDelay()
    {
        TimeSpan rateLimitMax = Resilience.ComputeMaxRetryDelay(TimeSpan.FromSeconds(10));
        TimeSpan defaultMax = Resilience.ComputeMaxRetryDelay(TimeSpan.FromMilliseconds(200));
        Assert(rateLimitMax >= TimeSpan.FromSeconds(40), $"Expected MaxDelay >= 40s for 10s delay (actual={rateLimitMax}).");
        Assert(defaultMax == TimeSpan.FromSeconds(5), $"Expected default MaxDelay == 5s (actual={defaultMax}).");
    }
}
