using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using MyCoolHarness.MainProject.Constants;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Infrastructure;
using MyCoolHarness.MainProject.Services.Platform;
using MyCoolHarness.MainProject.Services.Providers;
using MyCoolHarness.MainProject.Services.Tools;
using MyCoolHarness.MainProject.Services.Transcript;
using MyCoolHarness.MainProject.zTests;

namespace MyCoolHarness.Verification;

/// <summary>Runs multimodal MIME detection, provider strict-guard, ephemeral zero-disk, and session crypto migration tests.</summary>
static class ProviderAndCryptoTests
{
    const string TempRoot = @"C:\C\MyCoolHarnessBuildTemp\RuntimeTests";

    static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    static int _mockToolSyncCount;
    static bool _mockFailModelSelect;
    static bool _mockFailSystemInstructions;

    /// <summary>Executes all four provider, MIME, ephemeral, and encryption verification tests.</summary>
    /// <returns>Summary containing pass/fail counts and per-test output lines.</returns>
    public static async Task<RuntimeTestSummary> RunAllAsync()
    {
        string testDir = Path.Combine(TempRoot, "Provider_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);

        (string Name, Func<Task> Body)[] tests =
        [
            ("MultimodalMimeMagicBytesAndBmpToPngTest", () => Task.Run(TestMultimodalMimeAndBmpToPng)),
            ("ThreeProvidersMultimodalAndStrictGuardTest", () => TestThreeProvidersAsync(testDir)),
            ("EphemeralZeroDiskFootprintTest", () => TestEphemeralZeroDiskAsync(testDir)),
            ("SessionCryptoDpapiAndAesGcmMigrationTest", () => TestSessionCryptoMigrationAsync(testDir))
        ];

        return await FeatureAndRegressionTests.ExecuteSuiteAsync(tests);
    }

    static void TestMultimodalMimeAndBmpToPng()
    {
        byte[] pngBytes = BuildMinimalPng2x2();
        AttachmentMimeResult pngResult = AttachmentMimeDetector.DetectAndNormalize("unknown.bin", pngBytes, "application/octet-stream");
        FeatureAndRegressionTests.Assert(pngResult.MimeType == "image/png" && pngResult.IsVisualImage && pngResult.Width == 2 && pngResult.Height == 2,
            $"PNG magic detection failed (mime={pngResult.MimeType}, visual={pngResult.IsVisualImage}, {pngResult.Width}x{pngResult.Height}).");

        byte[] jpegBytes = BuildMinimalJpeg4x2();
        AttachmentMimeResult jpegResult = AttachmentMimeDetector.DetectAndNormalize("photo.bin", jpegBytes, "application/octet-stream");
        FeatureAndRegressionTests.Assert(jpegResult.MimeType == "image/jpeg" && jpegResult.IsVisualImage && jpegResult.Width == 4 && jpegResult.Height == 2,
            $"JPEG magic detection failed (mime={jpegResult.MimeType}, visual={jpegResult.IsVisualImage}, {jpegResult.Width}x{jpegResult.Height}).");

        byte[] bmpBytes = BuildMinimalBmp2x2Rgb24();
        AttachmentMimeResult bmpResult = AttachmentMimeDetector.DetectAndNormalize("frame.bin", bmpBytes, "application/octet-stream");
        FeatureAndRegressionTests.Assert(bmpResult.MimeType == "image/png" && bmpResult.IsVisualImage && bmpResult.Width == 2 && bmpResult.Height == 2,
            $"BMP->PNG detection failed (mime={bmpResult.MimeType}, visual={bmpResult.IsVisualImage}, {bmpResult.Width}x{bmpResult.Height}).");
        FeatureAndRegressionTests.Assert(bmpResult.NormalizedBytes.AsSpan().StartsWith(PngSignature),
            "BMP transcoded payload must begin with PNG magic bytes.");
    }

    static async Task TestThreeProvidersAsync(string testDir)
    {
        byte[] pngBytes = BuildMinimalPng2x2();
        string pngBase64 = Convert.ToBase64String(pngBytes);
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> fakeReader =
            static item => (true, Convert.ToBase64String(BuildMinimalPng2x2()), "image/png");

        AttachmentItem userImage = new() { Id = "uimg1", FileName = "ui.png", MimeType = "image/png", IsVisualImage = true, StoragePath = "ephemeral://attachment/uimg1" };
        AttachmentItem toolShot = new() { Id = "timg1", FileName = "shot.png", MimeType = "image/png", IsVisualImage = true, StoragePath = "ephemeral://attachment/timg1" };
        ToolCallRecord callRecord = new() { CallId = "call1", ToolName = "CaptureScreen", ArgumentsJson = "{}" };
        HarnessSession session = new()
        {
            Id = "multimodal-" + Guid.NewGuid().ToString("N"),
            Messages =
            [
                new() { Id = "m1", Role = ChatRole.User, Content = "Inspect image", Attachments = [userImage] },
                new() { Id = "m2", Role = ChatRole.Assistant, ToolCalls = [callRecord] },
                new() { Id = "m3", Role = ChatRole.Tool, Content = "captured", ToolCalls = [callRecord], Attachments = [toolShot] }
            ]
        };

        ProviderTurnRequest request = new(session, "System rule", [], "gemini-4-neon", ThinkingLevel.High, 0.5, 4096);
        VerifyGeminiPayload(request, fakeReader, pngBase64);
        VerifyLlamaPayloadAndMmproj(testDir, request, fakeReader, pngBase64);
        await VerifyAiStudioGuardsAsync();
    }

    static void VerifyGeminiPayload(
        ProviderTurnRequest request,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> fakeReader,
        string pngBase64)
    {
        bool ok = GeminiPayloadCompiler.TryBuildGenerateContentPayload(request, fakeReader, out JsonObject? payload, out ProviderErrorCode errCode, out string errMsg);
        FeatureAndRegressionTests.Assert(ok && payload is not null, $"GeminiPayloadCompiler failed: {errCode} {errMsg}");

        JsonArray? contents = payload?["contents"] as JsonArray;
        JsonObject? userInline = contents?[0]?["parts"]?.AsArray()
            .Select(static part => part?["inlineData"] as JsonObject)
            .FirstOrDefault(static node => node is not null);
        JsonObject? toolInline = contents?[2]?["parts"]?.AsArray()
            .Select(static part => part?["inlineData"] as JsonObject)
            .FirstOrDefault(static node => node is not null);

        FeatureAndRegressionTests.Assert(userInline is not null && toolInline is not null,
            $"Expected inlineData in both user and tool turns (user={userInline is not null}, tool={toolInline is not null}).");
        FeatureAndRegressionTests.Assert(userInline?["mimeType"]?.GetValue<string>() == "image/png" &&
            userInline["data"]?.GetValue<string>() == pngBase64 &&
            toolInline?["mimeType"]?.GetValue<string>() == "image/png" &&
            toolInline["data"]?.GetValue<string>() == pngBase64,
            "Gemini inlineData mimeType/data values must match the image payload.");
    }

    static void VerifyLlamaPayloadAndMmproj(
        string testDir,
        ProviderTurnRequest request,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> fakeReader,
        string pngBase64)
    {
        string ggufDir = Path.Combine(testDir, "GgufModels");
        Directory.CreateDirectory(ggufDir);
        string modelPath = Path.Combine(ggufDir, "test-model.gguf");
        string mmprojPath = Path.Combine(ggufDir, "mmproj-model-f16.gguf");
        File.WriteAllText(modelPath, "GGUF");
        File.WriteAllText(mmprojPath, "MMPROJ");

        string? resolved = LlamaServerProcessManager.ResolveMmprojPath(modelPath);
        FeatureAndRegressionTests.Assert(string.Equals(resolved, Path.GetFullPath(mmprojPath), StringComparison.OrdinalIgnoreCase),
            $"ResolveMmprojPath failed (resolved={resolved}).");
        string args = LlamaServerProcessManager.BuildLaunchArguments(modelPath, 11435, 16384, "auto", 256, resolved);
        FeatureAndRegressionTests.Assert(args.Contains("--mmproj", StringComparison.Ordinal), "Launch args must contain --mmproj.");

        JsonObject? visionPayload = LlamaCppProvider.BuildChatCompletionPayload(request, serverSupportsVision: true, fakeReader, out ProviderErrorCode okErr, out _);
        FeatureAndRegressionTests.Assert(visionPayload is not null && okErr == ProviderErrorCode.None, "Vision-enabled llama payload must succeed.");
        string expectedUrl = $"data:image/png;base64,{pngBase64}";
        bool hasImageUrl = (visionPayload?["messages"] as JsonArray)?
            .Select(static msg => msg?["content"] as JsonArray)
            .Where(static arr => arr is not null)
            .SelectMany(static arr => arr?.ToArray() ?? [])
            .Any(part => part?["type"]?.GetValue<string>() == "image_url" &&
                part["image_url"]?["url"]?.GetValue<string>() == expectedUrl) ?? false;
        FeatureAndRegressionTests.Assert(hasImageUrl, "Llama vision payload must contain data URI image_url.");

        JsonObject? textOnlyPayload = LlamaCppProvider.BuildChatCompletionPayload(request, serverSupportsVision: false, fakeReader, out ProviderErrorCode noVisionErr, out _);
        FeatureAndRegressionTests.Assert(textOnlyPayload is null && noVisionErr == ProviderErrorCode.VisionNotSupported,
            $"Text-only llama payload must fail with VisionNotSupported (actual={noVisionErr}).");
    }

    static async Task VerifyAiStudioGuardsAsync()
    {
        FeatureAndRegressionTests.Assert(!AiStudioWebProvider.VerifyAttachmentUploadResult(0, 0, 1, true),
            "Fake ok upload with unchanged chip count must be rejected.");
        FeatureAndRegressionTests.Assert(AiStudioWebProvider.VerifyAttachmentUploadResult(0, 1, 1, true),
            "Valid upload with incremented chip count and cleared spinner must pass.");

        Func<string, string?, bool, CancellationToken, Task<AiStudioBridgeStatus>>? originalEnsure = AiStudioBrowserBridge.EnsureSessionWindowHandler;
        Func<string, string, CancellationToken, Task<string?>>? originalEval = AiStudioBrowserBridge.EvaluateScriptHandler;
        try
        {
            AiStudioBrowserBridge.EnsureSessionWindowHandler = static (_, url, _, _) =>
                Task.FromResult(new AiStudioBridgeStatus(true, true, url ?? string.Empty, false, BrowserIdentityCatalog.ChromeWin11.Id, "Mock ready"));
            AiStudioBrowserBridge.EvaluateScriptHandler = MockEvaluateAiStudioScriptAsync;

            _mockFailModelSelect = true;
            _mockFailSystemInstructions = false;
            ProviderStreamEvent modelErr = await RunSingleAiStudioTurnAsync("aistudio-model-fail-" + Guid.NewGuid().ToString("N"), []);
            FeatureAndRegressionTests.Assert(modelErr.Kind == ProviderStreamEventKind.Error && modelErr.ErrorCode == ProviderErrorCode.ProtocolError,
                $"SelectModel failure must emit ProtocolError (actual={modelErr.Kind}/{modelErr.ErrorCode}).");

            _mockFailModelSelect = false;
            _mockFailSystemInstructions = true;
            ProviderStreamEvent sysErr = await RunSingleAiStudioTurnAsync("aistudio-sys-fail-" + Guid.NewGuid().ToString("N"), []);
            FeatureAndRegressionTests.Assert(sysErr.Kind == ProviderStreamEventKind.Error && sysErr.ErrorCode == ProviderErrorCode.ProtocolError,
                $"SetSystemInstructions failure must emit ProtocolError (actual={sysErr.Kind}/{sysErr.ErrorCode}).");

            _mockFailModelSelect = false;
            _mockFailSystemInstructions = false;
            Interlocked.Exchange(ref _mockToolSyncCount, 0);
            string hashSessionId = "aistudio-hash-" + Guid.NewGuid().ToString("N");
            ToolDefinition toolAlpha = new("AlphaTool", "Test", "Alpha", []);
            ToolDefinition toolBeta = new("BetaTool", "Test", "Beta", []);

            await RunSingleAiStudioTurnAsync(hashSessionId, [toolAlpha]);
            FeatureAndRegressionTests.Assert(Volatile.Read(ref _mockToolSyncCount) == 1, "Initial tool list must sync once.");

            await RunSingleAiStudioTurnAsync(hashSessionId, [toolBeta]);
            FeatureAndRegressionTests.Assert(Volatile.Read(ref _mockToolSyncCount) == 2,
                "Same tool count with different tool name must trigger canonical hash re-sync.");
        }
        finally
        {
            AiStudioBrowserBridge.EnsureSessionWindowHandler = originalEnsure;
            AiStudioBrowserBridge.EvaluateScriptHandler = originalEval;
        }
    }

    static async Task<ProviderStreamEvent> RunSingleAiStudioTurnAsync(string sessionId, IReadOnlyList<ToolDefinition> tools)
    {
        HarnessSession session = new()
        {
            Id = sessionId,
            Messages = [new() { Id = "u1", Role = ChatRole.User, Content = "Ping" }]
        };
        ProviderTurnRequest req = new(session, "Sys", tools, "gemini-4-neon", ThinkingLevel.High, 0.7, 1024);
        ProviderStreamEvent lastEvent = new(ProviderStreamEventKind.Completed);
        await foreach (ProviderStreamEvent ev in AiStudioWebProvider.Shared.StreamTurnAsync(req))
        {
            lastEvent = ev;
        }

        return lastEvent;
    }

    static Task<string?> MockEvaluateAiStudioScriptAsync(string sessionId, string script, CancellationToken ct)
    {
        if (script.Contains("dismissedCount", StringComparison.Ordinal))
            return Task.FromResult<string?>("""{"ok":true,"dismissedCount":0}""");
        if (script.Contains("async function selectModel", StringComparison.Ordinal))
            return Task.FromResult<string?>(_mockFailModelSelect ? """{"ok":false,"error":"model_not_found"}""" : """{"ok":true}""");
        if (script.Contains("async function setSystemInstructions", StringComparison.Ordinal))
            return Task.FromResult<string?>(_mockFailSystemInstructions ? """{"ok":false,"error":"textarea_missing"}""" : """{"ok":true}""");
        if (script.Contains("async function applyGenerationControls", StringComparison.Ordinal))
            return Task.FromResult<string?>("""{"ok":true,"thinkingLevel":"High","maxOutputTokens":"1024","temperature":"0.7"}""");
        if (script.Contains("toolsGroupHeader", StringComparison.Ordinal))
            return Task.FromResult<string?>("""{"ok":true}""");
        if (script.Contains("async function setFunctionDeclarations", StringComparison.Ordinal))
        {
            Interlocked.Increment(ref _mockToolSyncCount);
            return Task.FromResult<string?>("""{"ok":true}""");
        }
        if (script.Contains("async function sendPrompt", StringComparison.Ordinal))
            return Task.FromResult<string?>("""{"ok":false,"error":"stop_after_sync","turnsCountBefore":0}""");
        return Task.FromResult<string?>("""{"ok":true}""");
    }

    static async Task TestEphemeralZeroDiskAsync(string testDir)
    {
        string sourceFile = Path.Combine(testDir, "EphemeralCheckpointSource.txt");
        File.WriteAllText(sourceFile, "EPHEMERAL_SOURCE_CONTENT");

        await Task.Delay(150);
        string checkpointsDir = Path.Combine(AppPaths.AppCache, "Checkpoints");
        string toolOutputsDir = Path.Combine(AppPaths.AppCache, "ToolOutputs");
        string logPath = Logger.LogFileName;

        (int SessionsCount, long SessionsBytes) sessionsBefore = SnapshotDirectory(AppPaths.SessionsDirectory);
        (int CkptCount, long CkptBytes) ckptBefore = SnapshotDirectory(checkpointsDir);
        (int OutCount, long OutBytes) outBefore = SnapshotDirectory(toolOutputsDir);
        long logBytesBefore = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
        string secretMarker = "EPHEMERAL_ZERO_TRACE_" + Guid.NewGuid().ToString("N");
        string ephemeralSessionId = string.Empty;

        using (Logger.BeginEphemeralScope())
        {
            HarnessSession session = TranscriptStore.Shared.CreateSession(testDir, LlmProviderKind.GeminiApi, "gemini-4-neon", isEphemeral: true, title: secretMarker);
            ephemeralSessionId = session.Id;
            AttachmentItem attachment = await SessionAttachmentService.Shared.AddAttachmentFromBytesAsync(session.Id, isEphemeral: true, "shot.png", BuildMinimalPng2x2());
            FileCheckpointRecord checkpoint = await FileCheckpointService.Shared.CaptureAsync(session.Id, sourceFile, isEphemeral: true);
            (_, string? fullOutputRef, _, bool truncated) = ToolOutputGuard.Shared.GuardOutput(session.Id, "ReadFile", new string('Z', 15_000), isEphemeral: true);
            Logger.Log(secretMarker, PrintToConsole: false, WriteToDisk: true);

            FeatureAndRegressionTests.Assert(attachment.StoragePath.StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal), "Ephemeral attachment URI mismatch.");
            FeatureAndRegressionTests.Assert(checkpoint.StorageRef.StartsWith(AppConstants.EphemeralCheckpointPrefix, StringComparison.Ordinal), "Ephemeral checkpoint URI mismatch.");
            FeatureAndRegressionTests.Assert(truncated && fullOutputRef is not null && fullOutputRef.StartsWith(AppConstants.EphemeralToolOutputPrefix, StringComparison.Ordinal),
                "Ephemeral tool output URI mismatch.");
        }

        TranscriptStore.Shared.ClearEphemeralSession(ephemeralSessionId);
        FileCheckpointService.Shared.ClearEphemeralSession(ephemeralSessionId);
        ToolOutputGuard.Shared.ClearEphemeralSession(ephemeralSessionId);

        await Task.Delay(150);
        FeatureAndRegressionTests.Assert(SnapshotDirectory(AppPaths.SessionsDirectory) == sessionsBefore, "Ephemeral session wrote bytes/files to SessionsDirectory.");
        FeatureAndRegressionTests.Assert(SnapshotDirectory(checkpointsDir) == ckptBefore, "Ephemeral checkpoint wrote bytes/files to Checkpoints.");
        FeatureAndRegressionTests.Assert(SnapshotDirectory(toolOutputsDir) == outBefore, "Ephemeral tool output wrote bytes/files to ToolOutputs.");
        long logBytesAfter = File.Exists(logPath) ? new FileInfo(logPath).Length : 0;
        FeatureAndRegressionTests.Assert(logBytesAfter == logBytesBefore, $"Ephemeral scope wrote log bytes (before={logBytesBefore}, after={logBytesAfter}).");
        FeatureAndRegressionTests.Assert(!Logger.GetAllLogsText().Contains(secretMarker, StringComparison.Ordinal), "Ephemeral marker leaked to Logger memory buffer.");
    }

    static async Task TestSessionCryptoMigrationAsync(string testDir)
    {
        const string vaultPassword = "StrongTestPassword!2026";
        string markerTitle = "CryptoRoundTrip_" + Guid.NewGuid().ToString("N");
        string markerContent = "SecretMessage_" + Guid.NewGuid().ToString("N");

        try
        {
            if (SessionCryptoService.Shared.ActiveMode != SessionEncryptionMode.WindowsDpapi)
                await TranscriptStore.Shared.MigrateEncryptionMode(SessionEncryptionMode.WindowsDpapi);

            HarnessSession session = TranscriptStore.Shared.CreateSession(testDir, LlmProviderKind.GeminiApi, "gemini-4-carbon", isEphemeral: false, title: markerTitle);
            session.Messages.Add(new ChatMessage { Id = "cmsg1", Role = ChatRole.User, Content = markerContent });
            TranscriptStore.Shared.SaveSession(session);

            string sessionPath = Path.Combine(AppPaths.SessionsDirectory, session.Id + ".mch");
            FeatureAndRegressionTests.Assert(File.ReadAllText(sessionPath).StartsWith(AppConstants.SessionEncryptionPrefixDpapi, StringComparison.Ordinal),
                "Session must start encrypted with MCH1:DPAPI:.");

            await TranscriptStore.Shared.MigrateEncryptionMode(SessionEncryptionMode.UserPassword, vaultPassword);
            FeatureAndRegressionTests.Assert(File.ReadAllText(sessionPath).StartsWith(AppConstants.SessionEncryptionPrefixAesGcm, StringComparison.Ordinal),
                "Session must migrate to MCH1:AESGCM:.");

            SessionCryptoService.Shared.LockVault();
            IReadOnlyList<SessionSummary> lockedSummaries = TranscriptStore.Shared.ListSummaries();
            SessionSummary? lockedItem = lockedSummaries.FirstOrDefault(s => string.Equals(s.Id, session.Id, StringComparison.Ordinal));
            FeatureAndRegressionTests.Assert(lockedItem is { IsLockedByPassword: true }, "Locked session must appear with IsLockedByPassword == true without throwing.");

            FeatureAndRegressionTests.Assert(!SessionCryptoService.Shared.UnlockWithPassword("WrongPassword!"), "Wrong password must fail unlock.");
            FeatureAndRegressionTests.Assert(SessionCryptoService.Shared.UnlockWithPassword(vaultPassword), "Correct password must unlock vault.");

            HarnessSession? unlocked = TranscriptStore.Shared.LoadSession(session.Id);
            FeatureAndRegressionTests.Assert(unlocked is not null && unlocked.Title == markerTitle && unlocked.Messages.Any(m => m.Content == markerContent),
                "Unlocked session content must round-trip identically.");

            await TranscriptStore.Shared.MigrateEncryptionMode(SessionEncryptionMode.WindowsDpapi);
            FeatureAndRegressionTests.Assert(File.ReadAllText(sessionPath).StartsWith(AppConstants.SessionEncryptionPrefixDpapi, StringComparison.Ordinal),
                "Session must migrate back to MCH1:DPAPI:.");
        }
        finally
        {
            if (SessionCryptoService.Shared.ActiveMode == SessionEncryptionMode.UserPassword)
            {
                if (!SessionCryptoService.Shared.IsPasswordVaultUnlocked)
                    SessionCryptoService.Shared.UnlockWithPassword(vaultPassword);
                if (SessionCryptoService.Shared.IsPasswordVaultUnlocked)
                    await TranscriptStore.Shared.MigrateEncryptionMode(SessionEncryptionMode.WindowsDpapi);
            }
        }
    }

    static (int FileCount, long TotalBytes) SnapshotDirectory(string directory)
    {
        if (!Directory.Exists(directory)) return (0, 0);
        int count = 0;
        long bytes = 0;
        foreach (string file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            count++;
            bytes += new FileInfo(file).Length;
        }

        return (count, bytes);
    }

    static byte[] BuildMinimalPng2x2()
    {
        byte[] scanlines = [0, 255, 0, 0, 0, 255, 0, 0, 0, 0, 255, 255, 255, 255];
        using MemoryStream zlibBuf = new();
        using (ZLibStream zlib = new(zlibBuf, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(scanlines, 0, scanlines.Length);

        byte[] idat = zlibBuf.ToArray();
        byte[] ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), 2);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), 2);
        ihdr[8] = 8;
        ihdr[9] = 2;

        using MemoryStream png = new();
        png.Write(PngSignature, 0, PngSignature.Length);
        WriteChunk(png, "IHDR"u8, ihdr);
        WriteChunk(png, "IDAT"u8, idat);
        WriteChunk(png, "IEND"u8, []);
        return png.ToArray();
    }

    static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header[..4], data.Length);
        type.CopyTo(header[4..8]);
        output.Write(header);
        if (!data.IsEmpty) output.Write(data);
        uint crc = ComputeCrc32(type, data);
        Span<byte> crcBuf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBuf, crc);
        output.Write(crcBuf);
    }

    static uint ComputeCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        foreach (byte b in type) crc = StepCrc(crc, b);
        foreach (byte b in data) crc = StepCrc(crc, b);
        return ~crc;
    }

    static uint StepCrc(uint crc, byte value)
    {
        crc ^= value;
        for (int i = 0; i < 8; i++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        return crc;
    }

    static byte[] BuildMinimalJpeg4x2() =>
    [
        0xFF, 0xD8,
        0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00, 0x00,
        0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x02, 0x00, 0x04, 0x01, 0x01, 0x11, 0x00,
        0xFF, 0xD9
    ];

    static byte[] BuildMinimalBmp2x2Rgb24()
    {
        byte[] bmp = new byte[54 + 16];
        bmp[0] = 0x42;
        bmp[1] = 0x4D;
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2, 4), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10, 4), 54);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18, 4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22, 4), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(26, 2), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28, 2), 24);
        bmp[54] = 0; bmp[55] = 0; bmp[56] = 255;
        bmp[57] = 0; bmp[58] = 255; bmp[59] = 0;
        bmp[62] = 255; bmp[63] = 0; bmp[64] = 0;
        bmp[65] = 255; bmp[66] = 255; bmp[67] = 255;
        return bmp;
    }
}
