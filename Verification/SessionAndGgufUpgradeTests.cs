using MyCoolHarness.MainProject.Constants;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Infrastructure;
using MyCoolHarness.MainProject.Services.Agent;
using MyCoolHarness.MainProject.Services.Providers;
using MyCoolHarness.MainProject.Services.State;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.Verification;

/// <summary>Verifies session lifecycle, branching, message editing, export/import, templates, compaction, and GGUF/GPU probing.</summary>
static class SessionAndGgufUpgradeTests
{
    const string TempRoot = @"C:\C\MyCoolHarnessBuildTemp\RuntimeTests";

    /// <summary>Executes all v2.1 session, transcript, template, and GGUF device/shard tests.</summary>
    /// <returns>Aggregated pass/fail counts and per-test status lines.</returns>
    public static async Task<RuntimeTestSummary> RunAllAsync()
    {
        string testDir = Path.Combine(TempRoot, "Upgrade_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);

        (string Name, Func<Task> Body)[] tests =
        [
            ("SessionForkPinArchiveSearchAndDeleteTest", () => TestSessionForkAndOrganizationAsync(testDir)),
            ("MessageEditBookmarkCollapseTrimAndVisibleCountTest", () => Task.Run(() => TestMessageMutations(testDir))),
            ("EphemeralToPersistentPromotionTest", () => TestEphemeralPromotionAsync(testDir)),
            ("SessionExportAllFormatsAndImportRoundTripTest", () => TestExportAndImportAsync(testDir)),
            ("PromptTemplatesAndManualCompactionTest", () => Task.Run(() => TestTemplatesAndCompaction(testDir))),
            ("GgufShardZeroByteFilterAndDiscreteGpuOrderTest", () => Task.Run(() => TestGgufFilterAndDiscreteGpu(testDir)))
        ];

        return await FeatureAndRegressionTests.ExecuteSuiteAsync(tests);
    }

    static async Task TestSessionForkAndOrganizationAsync(string testDir)
    {
        HarnessSession root = TranscriptStore.Shared.CreateSession(testDir, LlmProviderKind.LlamaCpp, "qwen3-1.7b", title: "RootBranchAlpha");
        byte[] sampleAttachment = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        AttachmentItem att = await SessionAttachmentService.Shared.AddAttachmentFromBytesAsync(root.Id, isEphemeral: false, "diagram.txt", "HELLO_BRANCH_ATTACHMENT"u8.ToArray(), "text/plain");

        root.Messages.Add(new ChatMessage { Id = "u1", Role = ChatRole.User, Content = "UNIQUE_FORK_KEYWORD_OMEGA", Attachments = [att] });
        root.Messages.Add(new ChatMessage { Id = "a1", Role = ChatRole.Assistant, Content = "First reply", ModelId = "qwen3-1.7b", InputTokens = 100, OutputTokens = 40 });
        root.Messages.Add(new ChatMessage { Id = "u2", Role = ChatRole.User, Content = "Later turn after fork point" });
        root.AiStudioPromptUrl = "https://aistudio.google.com/prompts/existing123";
        TranscriptStore.Shared.SaveSession(root);
        _ = sampleAttachment;

        HarnessSession? forked = await TranscriptStore.Shared.ForkSessionAsync(root.Id, upToMessageId: "a1");
        FeatureAndRegressionTests.Assert(forked is not null, "ForkSessionAsync must return a branched session.");
        FeatureAndRegressionTests.Assert(forked?.ParentSessionId == root.Id && forked.ForkedFromMessageId == "a1", "Fork metadata mismatch.");
        FeatureAndRegressionTests.Assert(forked?.Messages.Count == 2, $"Fork up to a1 must contain 2 messages (actual={forked?.Messages.Count}).");
        FeatureAndRegressionTests.Assert(forked?.AiStudioPromptUrl is null, "Forked session must clear parent AiStudioPromptUrl.");
        FeatureAndRegressionTests.Assert(forked?.Messages[0].Attachments.Count == 1 && forked.Messages[0].Attachments[0].StoragePath != att.StoragePath,
            "Forked attachment must have an independent storage copy.");

        TranscriptStore.Shared.UpdateSessionFlags(root.Id, isPinned: true, isFavorite: true);
        TranscriptStore.Shared.UpdateSessionMetadata(root.Id, tags: ["csharp", "architecture"], notes: "Important note", customSystemPrompt: "Be concise");

        IReadOnlyList<SessionSearchHit> hits = TranscriptStore.Shared.SearchSessions("UNIQUE_FORK_KEYWORD_OMEGA");
        FeatureAndRegressionTests.Assert(hits.Any(h => h.SessionId == root.Id) && hits.Any(h => h.SessionId == forked?.Id),
            "Full-text search must match both root and forked sessions.");

        FeatureAndRegressionTests.Assert(TranscriptStore.Shared.DeleteSession(root.Id), "DeleteSession must delete root session.");
        FeatureAndRegressionTests.Assert(TranscriptStore.Shared.LoadSession(root.Id) is null, "Deleted root session must not load.");

        HarnessSession? reloadedFork = TranscriptStore.Shared.LoadSession(forked?.Id ?? string.Empty);
        FeatureAndRegressionTests.Assert(reloadedFork is not null &&
            SessionAttachmentService.Shared.TryReadBase64Payload(reloadedFork.Messages[0].Attachments[0], out string b64, out _) &&
            !string.IsNullOrEmpty(b64),
            "Forked session attachment must remain intact after deleting parent session.");

        if (forked is not null)
        {
            TranscriptStore.Shared.DeleteSession(forked.Id);
        }
    }

    static void TestMessageMutations(string testDir)
    {
        HarnessSession session = TranscriptStore.Shared.CreateSession(testDir, LlmProviderKind.GeminiApi, "gemini-4-neon", title: "MutationTest");
        ToolCallRecord call = new() { CallId = "tc1", ToolName = "ReadFile", ArgumentsJson = "{}", Status = ToolExecutionStatus.Succeeded };
        session.Messages.Add(new ChatMessage { Id = "m1", Role = ChatRole.User, Content = "Original question" });
        session.Messages.Add(new ChatMessage { Id = "m2", Role = ChatRole.Assistant, Content = string.Empty, ToolCalls = [call] });
        session.Messages.Add(new ChatMessage { Id = "m3", Role = ChatRole.Tool, Content = "file text", ToolCalls = [call] });
        session.Messages.Add(new ChatMessage { Id = "m4", Role = ChatRole.Assistant, Content = "Final answer" });
        TranscriptStore.Shared.SaveSession(session);

        try
        {
            SessionSummary summary = TranscriptSerializer.BuildSummary(session);
            FeatureAndRegressionTests.Assert(summary.MessageCount == 4 && summary.VisibleMessageCount < 4,
                $"VisibleMessageCount must exclude internal tool frames (raw={summary.MessageCount}, visible={summary.VisibleMessageCount}).");

            FeatureAndRegressionTests.Assert(AgentLoopService.Shared.UpdateMessageTextInPlace(session, "m1", "Edited question"), "In-place edit failed.");
            FeatureAndRegressionTests.Assert(session.Messages[0].Content == "Edited question" && session.Messages[0].EditedAtUtc.HasValue, "EditedAtUtc not stamped.");

            FeatureAndRegressionTests.Assert(AgentLoopService.Shared.ToggleMessageBookmark(session, "m4") && session.Messages[3].IsBookmarked, "Bookmark toggle failed.");
            FeatureAndRegressionTests.Assert(AgentLoopService.Shared.ToggleMessageCollapsed(session, "m4") && session.Messages[3].IsCollapsed, "Collapse toggle failed.");

            session.IsReadOnly = true;
            FeatureAndRegressionTests.Assert(!AgentLoopService.Shared.DeleteMessage(session, "m4"), "Read-only session must reject DeleteMessage.");
            session.IsReadOnly = false;

            FeatureAndRegressionTests.Assert(AgentLoopService.Shared.DeleteMessage(session, "m2", deleteSubsequent: false), "Single DeleteMessage failed.");
            FeatureAndRegressionTests.Assert(!session.Messages.Any(m => m.Id == "m3"), "Deleting assistant tool-call turn must also remove paired tool-result turn.");
        }
        finally
        {
            TranscriptStore.Shared.DeleteSession(session.Id);
        }
    }

    static async Task TestEphemeralPromotionAsync(string testDir)
    {
        HarnessSession ephemeral = TranscriptStore.Shared.CreateSession(testDir, LlmProviderKind.LlamaCpp, "qwen3", isEphemeral: true, title: "PromoteMe");
        AttachmentItem ramAtt = await SessionAttachmentService.Shared.AddAttachmentFromBytesAsync(ephemeral.Id, isEphemeral: true, "note.txt", "RAM_PAYLOAD_123"u8.ToArray(), "text/plain");
        ephemeral.Messages.Add(new ChatMessage { Id = "eu1", Role = ChatRole.User, Content = "Promote test", Attachments = [ramAtt] });

        FeatureAndRegressionTests.Assert(ramAtt.StoragePath.StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal), "Expected ephemeral attachment prefix.");

        HarnessSession? promoted = await TranscriptStore.Shared.ConvertEphemeralToPersistentAsync(ephemeral.Id);
        try
        {
            FeatureAndRegressionTests.Assert(promoted is { IsEphemeral: false }, "Promoted session must have IsEphemeral == false.");
            string diskAttPath = promoted?.Messages[0].Attachments[0].StoragePath ?? string.Empty;
            FeatureAndRegressionTests.Assert(!diskAttPath.StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal) && File.Exists(diskAttPath),
                $"Promoted attachment must be materialized on disk (path={diskAttPath}).");
            FeatureAndRegressionTests.Assert(File.Exists(Path.Combine(AppPaths.SessionsDirectory, ephemeral.Id + ".mch")),
                "Promoted session must exist as encrypted .mch file.");
        }
        finally
        {
            TranscriptStore.Shared.DeleteSession(ephemeral.Id);
        }
    }

    static async Task TestExportAndImportAsync(string testDir)
    {
        HarnessSession session = TranscriptStore.Shared.CreateSession(testDir, LlmProviderKind.AiStudioWeb, "gemini-4-carbon", title: "ExportDemo");
        session.Messages.Add(new ChatMessage { Id = "x1", Role = ChatRole.User, Content = "Explain clean markdown" });
        session.Messages.Add(new ChatMessage
        {
            Id = "x2",
            Role = ChatRole.Assistant,
            Content = "Clean output answer",
            ThinkingContent = "INTERNAL_THOUGHT_NOISE",
            ToolCalls = [new ToolCallRecord { CallId = "c1", ToolName = "RunPwsh", ArgumentsJson = "{\"cmd\":\"dir\"}", ResultSummary = "TOOL_NOISE_SUMMARY" }],
            InputTokens = 200,
            OutputTokens = 80,
            CacheHitTokens = 150
        });
        TranscriptStore.Shared.SaveSession(session);

        string? importedId = null;
        try
        {
            string cleanMd = SessionExportService.ExportToText(session, SessionExportFormat.CleanMarkdown);
            FeatureAndRegressionTests.Assert(cleanMd.Contains("Clean output answer", StringComparison.Ordinal) &&
                !cleanMd.Contains("INTERNAL_THOUGHT_NOISE", StringComparison.Ordinal) &&
                !cleanMd.Contains("TOOL_NOISE_SUMMARY", StringComparison.Ordinal),
                "CleanMarkdown must exclude thinking and tool noise.");

            string fullMd = SessionExportService.ExportToText(session, SessionExportFormat.FullMarkdown);
            FeatureAndRegressionTests.Assert(fullMd.Contains("INTERNAL_THOUGHT_NOISE", StringComparison.Ordinal), "FullMarkdown must include thinking details.");

            string html = SessionExportService.ExportToText(session, SessionExportFormat.Html);
            FeatureAndRegressionTests.Assert(html.Contains("<!DOCTYPE html>", StringComparison.OrdinalIgnoreCase), "HTML export must produce standalone document.");

            string jsonPath = Path.Combine(testDir, "exported.json");
            OperationResult<string> expRes = await SessionExportService.ExportToFileAsync(session, jsonPath, SessionExportFormat.Json);
            FeatureAndRegressionTests.Assert(expRes.Succeeded && File.Exists(jsonPath), "JSON file export failed.");

            OperationResult<HarnessSession> impRes = await SessionExportService.ImportFromFileAsync(jsonPath);
            FeatureAndRegressionTests.Assert(impRes.Succeeded && impRes.Value is not null && impRes.Value.Id != session.Id, "JSON import must create distinct session ID.");
            importedId = impRes.Value?.Id;
            FeatureAndRegressionTests.Assert(impRes.Value?.Messages.Count == 2, "Imported JSON session must preserve all messages.");

            SessionStatisticsSnapshot stats = SessionExportService.BuildStatistics(session, 10_000);
            FeatureAndRegressionTests.Assert(stats.UserTurns == 1 && stats.AssistantTurns == 1 && stats.TotalInputTokens == 200 && stats.TotalCacheHitTokens == 150,
                "SessionStatisticsSnapshot values mismatch.");
        }
        finally
        {
            TranscriptStore.Shared.DeleteSession(session.Id);
            if (!string.IsNullOrEmpty(importedId))
            {
                TranscriptStore.Shared.DeleteSession(importedId);
            }
        }
    }

    static void TestTemplatesAndCompaction(string testDir)
    {
        PromptTemplateItem created = PromptTemplateService.Shared.SaveCustomTemplate("Test Custom Tpl", "Testing", "Inspect {workspace} for {session}");
        try
        {
            IReadOnlyList<PromptTemplateItem> all = PromptTemplateService.Shared.GetAllTemplates();
            FeatureAndRegressionTests.Assert(all.Count >= 8 && all.Any(t => t.Id == created.Id), "Custom and built-in templates must be returned.");

            string expanded = PromptTemplateService.ExpandTemplate(created.Content, @"C:\DemoRepo", "AlphaChat");
            FeatureAndRegressionTests.Assert(expanded.Contains(@"C:\DemoRepo", StringComparison.Ordinal) && expanded.Contains("AlphaChat", StringComparison.Ordinal),
                $"Template variable expansion failed: {expanded}");
        }
        finally
        {
            PromptTemplateService.Shared.DeleteCustomTemplate(created.Id);
        }

        HarnessSession session = new() { Id = "compact-" + Guid.NewGuid().ToString("N"), WorkingDirectory = testDir };
        for (int i = 0; i < 10; i++)
        {
            session.Messages.Add(new ChatMessage { Id = $"cm{i}", Role = i % 2 == 0 ? ChatRole.User : ChatRole.Assistant, Content = $"Turn number {i} content" });
        }

        (bool compacted, _, _, int folded) = ContextCompactor.CompactNow(session, keepRecentMessages: 4);
        FeatureAndRegressionTests.Assert(compacted && folded >= 4 && session.Messages.Count < 10,
            $"CompactNow failed (compacted={compacted}, folded={folded}, remaining={session.Messages.Count}).");
    }

    static void TestGgufFilterAndDiscreteGpu(string testDir)
    {
        string ggufDir = Path.Combine(testDir, "ShardFilterModels");
        Directory.CreateDirectory(ggufDir);

        string zeroByte = Path.Combine(ggufDir, "empty-stub.gguf");
        string badMagic = Path.Combine(ggufDir, "corrupt.gguf");
        string shard1 = Path.Combine(ggufDir, "BigModel-00001-of-00003.gguf");
        string shard2 = Path.Combine(ggufDir, "BigModel-00002-of-00003.gguf");
        string shard3 = Path.Combine(ggufDir, "BigModel-00003-of-00003.gguf");

        File.WriteAllBytes(zeroByte, []);
        File.WriteAllText(badMagic, "NOT_A_GGUF_FILE");
        File.WriteAllText(shard1, "GGUF_PRIMARY_SHARD");
        File.WriteAllText(shard2, "GGUF_SECOND_SHARD");
        File.WriteAllText(shard3, "GGUF_THIRD_SHARD");

        IReadOnlyList<ModelDescriptor> scanned = LlamaServerProcessManager.ScanLocalGgufModels(ggufDir);
        FeatureAndRegressionTests.Assert(scanned.Count == 1 && string.Equals(scanned[0].LocalFilePath, shard1, StringComparison.OrdinalIgnoreCase),
            $"ScanLocalGgufModels must include only primary valid GGUF shard 1 (count={scanned.Count}).");

        // Verify discrete GPU selection works regardless of whether discrete GPU is index 1 or index 0!
        LlamaGpuDeviceInfo intelAt0 = new("Vulkan0", "Intel(R) UHD Graphics 630", IsCuda: false, IsDiscreteGpu: false, VulkanIndex: 0);
        LlamaGpuDeviceInfo nvidiaAt1 = new("Vulkan1", "NVIDIA GeForce GTX 1050", IsCuda: false, IsDiscreteGpu: true, VulkanIndex: 1);
        LlamaGpuDeviceInfo? pickedOrderA = LlamaServerDeviceProbe.SelectPreferredDevice([intelAt0, nvidiaAt1]);
        FeatureAndRegressionTests.Assert(pickedOrderA?.VulkanIndex == 1, "Must pick discrete GTX 1050 when enumerated at Vulkan1.");

        LlamaGpuDeviceInfo nvidiaAt0 = new("Vulkan0", "NVIDIA GeForce RTX 4070", IsCuda: false, IsDiscreteGpu: true, VulkanIndex: 0);
        LlamaGpuDeviceInfo intelAt1 = new("Vulkan1", "Intel(R) Iris Xe Graphics", IsCuda: false, IsDiscreteGpu: false, VulkanIndex: 1);
        LlamaGpuDeviceInfo? pickedOrderB = LlamaServerDeviceProbe.SelectPreferredDevice([nvidiaAt0, intelAt1]);
        FeatureAndRegressionTests.Assert(pickedOrderB?.VulkanIndex == 0, "Must pick discrete RTX 4070 when enumerated at Vulkan0.");

        string fitArgs = LlamaServerProcessManager.BuildLaunchArguments(shard1, 11435, 16384, "auto", 256, fitTargetMiB: 384);
        FeatureAndRegressionTests.Assert(fitArgs.Contains("--fit on", StringComparison.Ordinal) && !fitArgs.Contains("-ngl auto", StringComparison.Ordinal),
            $"Auto GPU layers must use --fit on without -ngl auto (args={fitArgs}).");
    }
}
