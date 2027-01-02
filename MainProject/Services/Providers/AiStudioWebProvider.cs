using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Platform;
using MyCoolHarness.MainProject.Services.State;
using MyCoolHarness.MainProject.Services.Transcript;
using Polly.Timeout;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Automates Google AI Studio inside isolated stealth WebView2 session windows with attachment-chip
/// upload verification, tool-switch locking, canonical tool hashing, snapshot reconciliation, and Polly rate-limit retries.
/// </summary>
public sealed class AiStudioWebProvider : ILlmProvider
{
    const bool IsLogEnabled = true;
    const string ProviderIdentifier = "AiStudioWeb";
    const string ProviderDisplayName = "Google AI Studio (Web)";
    const string NewChatUrl = "https://aistudio.google.com/prompts/new_chat";
    const string EmptyDeclarationsJson = "[]";
    const int DefaultContextWindowTokens = 1_048_576;
    const int Gemini4MaxOutputTokens = 1_048_576;
    const int Gemini3MaxOutputTokens = 65_536;
    const int RequiredStableCompletionPolls = 5;
    const int StreamPollIntervalMs = 150;
    const int MaxStreamPollMinutes = 15;
    const int MaxRateLimitRetries = 2;
    const int RateLimitBaseDelaySeconds = 10;
    const int MaxConsecutiveNullSnapshots = 5;

    /// <summary>Prompt rule injected on AI Studio Web turns to avoid missing thought signatures on parallel calls.</summary>
    public const string SingleToolCallRule = "Invoke at most one tool call per response turn.";

    /// <summary>Shared singleton instance.</summary>
    public static readonly AiStudioWebProvider Shared = new();

    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };
    static readonly IReadOnlyList<ModelDescriptor> DefaultModels =
    [
        new("gemini-4-neon", "Gemini Neon", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini4MaxOutputTokens, true, true),
        new("gemini-4-carbon", "Gemini Carbon", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini4MaxOutputTokens, true, true),
        new("gemini-helium", "Gemini Helium", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini4MaxOutputTokens, true, true),
        new("gemini-4-hydrogen", "Gemini Hydrogen", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini4MaxOutputTokens, true, true),
        new("gemini-3.8-flash", "Gemini 3.8 Flash", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini3MaxOutputTokens, true, true),
        new("gemini-3.5-flash-lite", "Gemini 3.5 Flash Lite", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini3MaxOutputTokens, true, true),
        new("gemini-3.1-pro-preview", "Gemini 3.1 Pro Preview", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini3MaxOutputTokens, true, true),
        new("gemini-3-flash-preview", "Gemini 3 Flash Preview", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini3MaxOutputTokens, true, true)
    ];

    readonly ConcurrentDictionary<string, SessionRuntimeState> _sessionStates = new(StringComparer.Ordinal);
    IReadOnlyList<ModelDescriptor>? _cachedLiveModels;
    int _lastKnownAuthenticated;
    string _lastActiveSessionId = "default";

    /// <summary>Subscribes to bridge authentication and conversation URL events.</summary>
    public AiStudioWebProvider() { AiStudioBrowserBridge.StatusChanged += HandleBridgeStatusChanged; AiStudioBrowserBridge.SessionPromptUrlChanged += HandleSessionPromptUrlChanged; }
    /// <inheritdoc />
    public LlmProviderKind Kind => LlmProviderKind.AiStudioWeb;
    /// <inheritdoc />
    public string ProviderId => ProviderIdentifier;
    /// <inheritdoc />
    public string DisplayName => ProviderDisplayName;
    /// <summary>Validates that composer attachment chips increased by <paramref name="expectedCount"/> and uploading stopped.</summary>
    /// <param name="beforeCount">Attachment chip count recorded prior to upload.</param>
    /// <param name="afterCount">Attachment chip count observed after upload.</param>
    /// <param name="expectedCount">Number of new files requested for this turn.</param>
    /// <param name="spinnerCleared">True when no upload progress indicator remains active.</param>
    /// <returns>True only when the upload spinner cleared and chip count increased by at least <paramref name="expectedCount"/>.</returns>
    public static bool VerifyAttachmentUploadResult(int beforeCount, int afterCount, int expectedCount, bool spinnerCleared) =>
        beforeCount >= 0 && afterCount >= 0 && expectedCount >= 0 && spinnerCleared &&
        (expectedCount == 0 || afterCount >= beforeCount + expectedCount);
    /// <summary>Appends numbered multimodal attachment markers for verified uploaded images to <paramref name="promptText"/>.</summary>
    /// <param name="promptText">Base user prompt text.</param>
    /// <param name="uploadedImages">Images confirmed uploaded into the composer chip strip.</param>
    /// <returns>Prompt text annotated with <c>[Attached multimodal image #i: FileName]</c> lines.</returns>
    public static string AppendAttachmentMarkers(string promptText, IReadOnlyList<AttachmentItem> uploadedImages)
    {
        if (uploadedImages is null || uploadedImages.Count == 0) return promptText ?? string.Empty;
        StringBuilder builder = new((promptText ?? string.Empty).TrimEnd());
        for (int i = 0; i < uploadedImages.Count; i++)
            builder.Append(builder.Length > 0 ? "\n" : string.Empty).Append("[Attached multimodal image #").Append(i + 1).Append(": ").Append(uploadedImages[i].FileName).Append(']');
        return builder.ToString();
    }
    /// <summary>Serializes tool definitions as AI Studio-compatible JSON Schema declarations with lowercase types and no <c>additionalProperties</c>.</summary>
    /// <param name="tools">Tools to serialize.</param>
    /// <returns>JSON array string accepted by AI Studio's Code Editor dialog.</returns>
    public static string BuildSanitizedFunctionDeclarationsJson(IReadOnlyList<ToolDefinition> tools) =>
        GeminiPayloadCompiler.BuildToolsDeclaration(tools ?? [])["functionDeclarations"]?.ToJsonString(IndentedJson)
            ?? throw new InvalidOperationException("Compiled tool declarations are missing 'functionDeclarations'.");
    /// <inheritdoc />
    public async Task<ProviderConnectionStatus> GetStatusAsync(CancellationToken ct = default)
    {
        string sessionId = Volatile.Read(ref _lastActiveSessionId);
        AiStudioBridgeStatus status = await AiStudioBrowserBridge.GetStatusAsync(sessionId, ct).WaitAsync(ct).ConfigureAwait(false);
        bool isBusy = _sessionStates.TryGetValue(sessionId, out SessionRuntimeState? state) && Volatile.Read(ref state.BusyFlag) == 1;
        ProviderErrorCode code = !status.IsInitialized ? ProviderErrorCode.ServerNotRunning
            : status.IsAuthenticated ? ProviderErrorCode.None : ProviderErrorCode.NotAuthenticated;
        string summary = !status.IsInitialized ? "AI Studio browser host unavailable"
            : status.IsAuthenticated ? "Connected to Google AI Studio" : "Sign in to Google AI Studio";
        return new ProviderConnectionStatus(Kind, status.IsInitialized && status.IsAuthenticated, isBusy, status.IsAuthenticated, summary, status.DiagnosticMessage, code);
    }
    /// <summary>Clears the cached live model list so the next <see cref="ListModelsAsync"/> call re-queries the DOM.</summary>
    public void InvalidateModelCache() => Volatile.Write(ref _cachedLiveModels, null);
    /// <inheritdoc />
    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(CancellationToken ct = default)
    {
        if (Volatile.Read(ref _cachedLiveModels) is { Count: > 0 } cached) return cached;
        IReadOnlyList<ModelDescriptor> fallback = DefaultModels;
        string sessionId = Volatile.Read(ref _lastActiveSessionId);
        AiStudioBridgeStatus status = await AiStudioBrowserBridge.GetStatusAsync(sessionId, ct).WaitAsync(ct).ConfigureAwait(false);
        if (!status.IsInitialized || !status.IsAuthenticated) return fallback;

        SessionRuntimeState state = _sessionStates.GetOrAdd(sessionId, static _ => new SessionRuntimeState());
        ModelListScriptResult? result;
        await state.DomLock.WaitAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        try { result = await EvaluateJsonAsync<ModelListScriptResult>(sessionId, AiStudioDomScripts.ListAvailableModelsJs, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log($"[AiStudioWeb] Model listing failed for session '{sessionId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); return fallback; }
        finally { state.DomLock.Release(); }
        if (result?.Ok != true || result.Models is null || result.Models.Count == 0)
        {
            string reason = result is null ? "null_or_unparseable_result" : !result.Ok ? (result.Error ?? "script_returned_not_ok") : "empty_model_list";
            Log($"[AiStudioWeb] Model listing returned fallback for session '{sessionId}': {reason}", LogLevel.Warning, isRun: IsLogEnabled);
            return fallback;
        }
        List<ModelDescriptor> models = [];
        foreach (ModelScriptItem item in result.Models)
        {
            string rawId = !string.IsNullOrWhiteSpace(item.Id) ? item.Id : (item.Subtitle ?? string.Empty);
            if (string.IsNullOrWhiteSpace(rawId)) continue;
            string id = rawId.Trim();
            bool isGemini4 = id.Contains("gemini-4", StringComparison.OrdinalIgnoreCase) || id.Contains("helium", StringComparison.OrdinalIgnoreCase);
            models.Add(new ModelDescriptor(id, string.IsNullOrWhiteSpace(item.Title) ? id : item.Title.Trim(), LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, isGemini4 ? Gemini4MaxOutputTokens : Gemini3MaxOutputTokens, true, true));
        }
        if (models.Count > 0) Volatile.Write(ref _cachedLiveModels, models);
        return models.Count > 0 ? models : fallback;
    }
    /// <inheritdoc />
    public Task SyncToolDeclarationsAsync(IReadOnlyList<ToolDefinition> tools, string sessionId, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        IReadOnlyList<ToolDefinition> safeTools = tools ?? [];
        string declarationsJson = safeTools.Count == 0 ? EmptyDeclarationsJson : BuildSanitizedFunctionDeclarationsJson(safeTools);
        return SyncToolDeclarationsCoreAsync(safeTools.Count, declarationsJson, ComputeSha256Hex(declarationsJson), sessionId, ct);
    }
    /// <inheritdoc />
    public async IAsyncEnumerable<ProviderStreamEvent> StreamTurnAsync(ProviderTurnRequest request, [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Session is null || string.IsNullOrWhiteSpace(request.Session.Id)) { yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: "Turn request session ID is missing."); yield break; }
        string sessionId = request.Session.Id;
        Volatile.Write(ref _lastActiveSessionId, sessionId);
        SessionRuntimeState state = _sessionStates.GetOrAdd(sessionId, static _ => new SessionRuntimeState());
        Interlocked.Exchange(ref state.BusyFlag, 1);
        try
        {
            string url = string.IsNullOrWhiteSpace(request.Session.AiStudioPromptUrl) ? NewChatUrl : request.Session.AiStudioPromptUrl;
            bool inPrivate = request.Session.IsEphemeral || Settings.AiStudioInPrivate.Value;
            AiStudioBridgeStatus bridge = await AiStudioBrowserBridge.EnsureSessionWindowAsync(sessionId, url, inPrivate, ct).WaitAsync(ct).ConfigureAwait(false);
            if (!bridge.IsInitialized || !bridge.IsAuthenticated)
            {
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error,
                    ErrorCode: bridge.IsInitialized ? ProviderErrorCode.NotAuthenticated : ProviderErrorCode.ServerNotRunning,
                    ErrorMessage: string.IsNullOrWhiteSpace(bridge.DiagnosticMessage) ? "AI Studio window is not authenticated." : bridge.DiagnosticMessage);
                yield break;
            }
            if (await PrepareTurnSurfaceAsync(request, state, ct).ConfigureAwait(false) is { } setupError) { yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: setupError); yield break; }
            (ProviderStreamEvent? submitError, int baselineTurnCount, string? lastPromptSent) = await SubmitTurnInputAsync(request, state, ct).ConfigureAwait(false);
            if (submitError is not null) { yield return submitError; yield break; }
            await foreach (ProviderStreamEvent ev in PollStreamWithRateLimitRetryAsync(sessionId, state, baselineTurnCount, lastPromptSent, ct).ConfigureAwait(false)) yield return ev;
        }
        finally { Interlocked.Exchange(ref state.BusyFlag, 0); }
    }
    /// <inheritdoc />
    public async Task CancelActiveTurnAsync(string sessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        BasicScriptResult? result = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioStreamScripts.StopGenerationJs, ct).ConfigureAwait(false);
        if (result?.Ok != true)
            Log($"[AiStudioWeb] Failed stopping generation for session '{sessionId}': {result?.Error ?? "null_or_unparseable_result"}", LogLevel.Warning, isRun: IsLogEnabled);
    }

    async Task SyncToolDeclarationsCoreAsync(int toolCount, string declarationsJson, string toolsHash, string sessionId, CancellationToken ct)
    {
        Volatile.Write(ref _lastActiveSessionId, sessionId);
        SessionRuntimeState state = _sessionStates.GetOrAdd(sessionId, static _ => new SessionRuntimeState());
        await state.DomLock.WaitAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        try { await SyncToolDeclarationsUnlockedAsync(state, toolCount, declarationsJson, toolsHash, sessionId, ct).ConfigureAwait(false); }
        finally { state.DomLock.Release(); }
    }

    static async Task SyncToolDeclarationsUnlockedAsync(SessionRuntimeState state, int toolCount, string declarationsJson, string toolsHash, string sessionId, CancellationToken ct)
    {
        if (toolCount == 0)
        {
            BasicScriptResult? disableResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.DisableFunctionCallingJs, ct).ConfigureAwait(false);
            if (disableResult?.Ok != true)
                throw new InvalidOperationException($"Failed to disable Function calling on AI Studio: {disableResult?.Error ?? "unknown_dom_error"}");
            Volatile.Write(ref state.LastToolsHash, toolsHash);
            return;
        }

        BasicScriptResult? lockResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.EnsureOnlyFunctionCallingEnabledJs, ct).ConfigureAwait(false);
        if (lockResult?.Ok != true) throw new InvalidOperationException($"Failed to enable Function calling exclusively on AI Studio: {lockResult?.Error ?? "unknown_dom_error"}");
        BasicScriptResult? saveResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.BuildSetFunctionDeclarationsScript(declarationsJson), ct).ConfigureAwait(false);
        if (saveResult?.Ok != true) throw new InvalidOperationException($"Failed to save AI Studio function declarations: {saveResult?.Error ?? "unknown_schema_error"}");
        Volatile.Write(ref state.LastToolsHash, toolsHash);
        Log($"[AiStudioWeb] Synced {toolCount} function declarations for session '{sessionId}'.", isRun: IsLogEnabled);
    }

    async Task<(ProviderStreamEvent? Error, int BaselineTurnCount, string? LastPromptSent)> SubmitTurnInputAsync(ProviderTurnRequest request, SessionRuntimeState state, CancellationToken ct)
    {
        await state.DomLock.WaitAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string sessionId = request.Session.Id;
            List<ChatMessage> messages = request.Session.Messages ?? [];
            int lastInputIndex = FindLastInputMessageIndex(messages);
            ChatMessage? lastMessage = lastInputIndex >= 0 ? messages[lastInputIndex] : null;
            if (lastMessage?.Role == ChatRole.Tool && state.HasPendingToolCards)
            {
                (string responsesJson, List<AttachmentItem> omittedImages) = BuildToolResponsesJson(messages, lastInputIndex);
                if (omittedImages.Count > 0)
                {
                    string warning = $"AI Studio Web function responses do not support embedded images; {omittedImages.Count} image(s) noted as omitted ({string.Join(", ", omittedImages.Select(static a => a.FileName))}).";
                    HarnessWorkspaceStore.Shared.LastStatusBanner = warning;
                    Log($"[AiStudioWeb] {warning}", LogLevel.Warning, isRun: IsLogEnabled);
                }
                SubmitScriptResult? submit = await EvaluateJsonAsync<SubmitScriptResult>(sessionId, AiStudioStreamScripts.BuildSubmitFunctionResponsesScript(responsesJson), ct).ConfigureAwait(false);
                if (submit?.Ok != true) return (new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: $"Failed submitting function response: {submit?.Error ?? "unknown_error"}"), 0, null);
                state.HasPendingToolCards = false;
                return (null, submit.TurnsCountBeforeSubmit, null);
            }

            (bool uploadOk, string? uploadError, List<AttachmentItem> uploadedImages) = await UploadTurnAttachmentsAsync(sessionId, lastMessage?.Attachments, ct).ConfigureAwait(false);
            if (!uploadOk) return (new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.AttachmentUploadFailed, ErrorMessage: uploadError ?? "Attachment upload verification failed."), 0, null);

            string promptSent = AppendAttachmentMarkers(lastMessage?.Content ?? string.Empty, uploadedImages);
            SubmitScriptResult? sendResult = await EvaluateJsonAsync<SubmitScriptResult>(sessionId, AiStudioStreamScripts.BuildSendPromptScript(promptSent), ct).ConfigureAwait(false);
            return sendResult?.Ok == true
                ? (null, sendResult.TurnsCountBefore, promptSent)
                : (new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: $"Failed sending prompt to AI Studio: {sendResult?.Error ?? "unknown_error"}"), 0, null);
        }
        finally { state.DomLock.Release(); }
    }

    async Task<string?> PrepareTurnSurfaceAsync(ProviderTurnRequest request, SessionRuntimeState state, CancellationToken ct)
    {
        string sessionId = request.Session.Id;
        if (string.IsNullOrWhiteSpace(request.ActiveModelId)) return "Active AI Studio model ID is missing.";
        await state.DomLock.WaitAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        try
        {
            BasicScriptResult? dismissResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.DismissBlockingOverlaysJs, ct).ConfigureAwait(false);
            if (dismissResult?.Ok != true) return $"Failed to dismiss blocking AI Studio overlays: {dismissResult?.Error ?? "unknown_dom_error"}";
            if (!string.Equals(state.LastModelId, request.ActiveModelId, StringComparison.OrdinalIgnoreCase))
            {
                BasicScriptResult? modelResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.BuildSelectModelScript(request.ActiveModelId), ct).ConfigureAwait(false);
                if (modelResult?.Ok != true)
                {
                    string errorDetail = modelResult?.Error ?? "model_selection_mismatch";
                    Log($"[AiStudioWeb] Model selection failed for '{request.ActiveModelId}': {errorDetail}", LogLevel.Warning, isRun: IsLogEnabled);
                    return $"Failed to select model '{request.ActiveModelId}' in AI Studio: {errorDetail}";
                }
                state.LastModelId = request.ActiveModelId;
            }
            string baseSystemPrompt = request.SystemPrompt ?? string.Empty;
            string effectiveSystemPrompt = baseSystemPrompt.Contains(SingleToolCallRule, StringComparison.OrdinalIgnoreCase)
                ? baseSystemPrompt
                : string.IsNullOrWhiteSpace(baseSystemPrompt) ? SingleToolCallRule : $"{baseSystemPrompt.TrimEnd()}\n\n{SingleToolCallRule}";
            if (!string.Equals(state.LastSystemPrompt, effectiveSystemPrompt, StringComparison.Ordinal))
            {
                BasicScriptResult? sysResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.BuildSetSystemInstructionsScript(effectiveSystemPrompt), ct).ConfigureAwait(false);
                if (sysResult?.Ok != true) return $"Failed to apply system instructions in AI Studio: {sysResult?.Error ?? "system_instructions_failed"}";
                state.LastSystemPrompt = effectiveSystemPrompt;
            }
            string? thinkingLevel = request.ThinkingLevel == ThinkingLevel.Off ? null : request.ThinkingLevel.ToString();
            int? maxOutputTokens = request.MaxOutputTokens > 0 ? request.MaxOutputTokens : null;
            string controlsJson = JsonSerializer.Serialize(new { thinkingLevel, maxOutputTokens, temperature = request.Temperature });
            if (!string.Equals(state.LastControlsJson, controlsJson, StringComparison.Ordinal))
            {
                GenerationControlsResult? controlsResult = await EvaluateJsonAsync<GenerationControlsResult>(sessionId, AiStudioDomScripts.BuildApplyGenerationControlsScript(controlsJson), ct).ConfigureAwait(false);
                if (ValidateGenerationControlsResult(controlsResult, thinkingLevel, maxOutputTokens) is { } controlsError) return controlsError;
                if (controlsResult?.Warnings is { Count: > 0 })
                    Log($"[AiStudioWeb] Generation control notes: {string.Join(", ", controlsResult.Warnings)}", LogLevel.Info, isRun: IsLogEnabled);
                state.LastControlsJson = controlsJson;
            }
            IReadOnlyList<ToolDefinition> tools = request.Tools ?? [];
            try
            {
                string declarationsJson = tools.Count == 0 ? EmptyDeclarationsJson : BuildSanitizedFunctionDeclarationsJson(tools);
                string toolsHash = ComputeSha256Hex(declarationsJson);
                if (!string.Equals(Volatile.Read(ref state.LastToolsHash), toolsHash, StringComparison.Ordinal))
                    await SyncToolDeclarationsUnlockedAsync(state, tools.Count, declarationsJson, toolsHash, sessionId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { return ex.Message; }
            return null;
        }
        finally { state.DomLock.Release(); }
    }

    async Task<(bool Succeeded, string? ErrorMessage, List<AttachmentItem> UploadedImages)> UploadTurnAttachmentsAsync(string sessionId, IReadOnlyList<AttachmentItem>? attachments, CancellationToken ct)
    {
        List<AttachmentItem> uploadedImages = [];
        if (attachments is null || attachments.Count == 0) return (true, null, uploadedImages);
        List<AttachmentItem> diskItems = [.. attachments.Where(static a => !(a.StoragePath ?? string.Empty).StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal))];
        List<AttachmentItem> ramItems = [.. attachments.Where(static a => (a.StoragePath ?? string.Empty).StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal))];

        if (diskItems.Count > 0 && await UploadDiskBatchWithVerificationAsync(sessionId, diskItems, ct).ConfigureAwait(false) is { Succeeded: false } diskErr)
            return (false, diskErr.ErrorMessage, uploadedImages);
        if (ramItems.Count > 0 && await UploadInMemoryBatchWithVerificationAsync(sessionId, ramItems, ct).ConfigureAwait(false) is { Succeeded: false } ramErr)
            return (false, ramErr.ErrorMessage, uploadedImages);

        uploadedImages.AddRange(attachments.Where(static item => item.IsVisualImage));
        return (true, null, uploadedImages);
    }

    async Task<(bool Succeeded, string? ErrorMessage)> UploadDiskBatchWithVerificationAsync(string sessionId, List<AttachmentItem> diskItems, CancellationToken ct)
    {
        string[] paths = [.. diskItems.Select(static item => item.StoragePath ?? string.Empty)];
        foreach (string path in paths)
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !File.Exists(path))
                return (false, $"Attachment file not found or not fully qualified on disk: '{path}'.");

        ChipCountResult? beforeResult = await EvaluateJsonAsync<ChipCountResult>(sessionId, AiStudioDomScripts.CountPromptAttachmentsJs, ct).ConfigureAwait(false);
        if (beforeResult is null) return (false, "Failed to read AI Studio composer attachment count before upload.");
        int beforeCount = beforeResult.Count;
        AiStudioFileUploadResult cdpResult = await AiStudioBrowserBridge.UploadDiskFilesAsync(sessionId, paths, ct).WaitAsync(ct).ConfigureAwait(false);
        if (cdpResult.Succeeded)
        {
            ChipCountResult? verify = await EvaluateJsonAsync<ChipCountResult>(sessionId, AiStudioDomScripts.BuildVerifyAttachmentsScript(beforeCount, diskItems.Count), ct).ConfigureAwait(false);
            if (verify is not null && VerifyAttachmentUploadResult(beforeCount, verify.AfterCount, diskItems.Count, verify.SpinnerCleared)) return (true, null);
        }

        Log($"[AiStudioWeb] CDP disk upload did not verify chips ({cdpResult.ErrorMessage}); trying DataTransfer fallback.", LogLevel.Warning, isRun: IsLogEnabled);
        return await UploadInMemoryBatchWithVerificationAsync(sessionId, diskItems, ct).ConfigureAwait(false);
    }

    async Task<(bool Succeeded, string? ErrorMessage)> UploadInMemoryBatchWithVerificationAsync(string sessionId, List<AttachmentItem> items, CancellationToken ct)
    {
        List<object> payloads = [];
        foreach (AttachmentItem item in items)
        {
            if (!SessionAttachmentService.Shared.TryReadBase64Payload(item, out string base64, out string mimeType))
                return (false, $"Could not read attachment payload for '{item.FileName}'.");
            payloads.Add(new { name = item.FileName, mimeType, base64 });
        }

        string payloadJson = JsonSerializer.Serialize(payloads);
        string lastError = "attachment_chip_missing";
        foreach (bool usePasteDrop in new[] { false, true })
        {
            ChipCountResult? beforeResult = await EvaluateJsonAsync<ChipCountResult>(sessionId, AiStudioDomScripts.CountPromptAttachmentsJs, ct).ConfigureAwait(false);
            if (beforeResult is null) return (false, "Failed to read AI Studio composer attachment count before upload.");
            int beforeCount = beforeResult.Count;
            UploadScriptResult? upload = await EvaluateJsonAsync<UploadScriptResult>(sessionId, AiStudioDomScripts.BuildInMemoryUploadScript(payloadJson, usePasteDrop), ct).ConfigureAwait(false);
            if (upload is not null && VerifyAttachmentUploadResult(upload.BeforeCount, upload.AfterCount, items.Count, upload.SpinnerCleared)) return (true, null);

            ChipCountResult? verify = await EvaluateJsonAsync<ChipCountResult>(sessionId, AiStudioDomScripts.BuildVerifyAttachmentsScript(beforeCount, items.Count), ct).ConfigureAwait(false);
            if (verify is not null && VerifyAttachmentUploadResult(beforeCount, verify.AfterCount, items.Count, verify.SpinnerCleared)) return (true, null);
            lastError = verify?.Error ?? upload?.Error ?? lastError;
        }

        Log($"[AiStudioWeb] Attachment upload verification failed for session '{sessionId}': {lastError}", LogLevel.Error, isRun: IsLogEnabled);
        return (false, $"Failed to attach {items.Count} file(s) in AI Studio composer ({lastError}). Prompt was not sent.");
    }

    async IAsyncEnumerable<ProviderStreamEvent> PollStreamWithRateLimitRetryAsync(string sessionId, SessionRuntimeState state, int baselineTurnCount, string? lastPromptSent, [EnumeratorCancellation] CancellationToken ct)
    {
        Channel<ProviderStreamEvent> channel = Channel.CreateUnbounded<ProviderStreamEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        using CancellationTokenSource producerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task producerTask = RunRateLimitRetryProducerAsync(sessionId, state, baselineTurnCount, lastPromptSent, channel.Writer, producerCts.Token);
        try
        {
            while (await channel.Reader.WaitToReadAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false))
                while (channel.Reader.TryRead(out ProviderStreamEvent? ev)) yield return ev;
            await producerTask.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            producerCts.Cancel();
            if (!producerTask.IsCompleted)
                _ = producerTask.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    async Task RunRateLimitRetryProducerAsync(string sessionId, SessionRuntimeState state, int baselineTurnCount, string? lastPromptSent, ChannelWriter<ProviderStreamEvent> writer, CancellationToken ct)
    {
        int currentBaseline = baselineTurnCount, attempt = 0;
        ProviderStreamEvent? lastRateLimit = null;
        try
        {
            await Resilience.ExecuteResilientlyAsync(
                async attemptToken =>
                {
                    if (attempt > 0)
                    {
                        int? nextBaseline = await TryRestartRateLimitedTurnAsync(sessionId, lastPromptSent, attemptToken).ConfigureAwait(false);
                        if (nextBaseline is null) { if (lastRateLimit is not null) writer.TryWrite(lastRateLimit); return; }
                        currentBaseline = nextBaseline.Value;
                    }
                    attempt++;
                    await foreach (ProviderStreamEvent ev in PollSingleStreamAttemptAsync(sessionId, state, currentBaseline, attemptToken).ConfigureAwait(false))
                    {
                        if (ev.Kind == ProviderStreamEventKind.Error && ev.ErrorCode == ProviderErrorCode.RateLimited && attempt <= MaxRateLimitRetries) { lastRateLimit = ev; throw new RateLimitRetryException(ev); }
                        writer.TryWrite(ev);
                    }
                },
                shouldRetry: static ex => ex is RateLimitRetryException, cancellationToken: ct, retryCount: MaxRateLimitRetries,
                attemptTimeout: TimeSpan.FromMinutes(MaxStreamPollMinutes), totalTimeout: TimeSpan.FromMinutes(MaxStreamPollMinutes * (MaxRateLimitRetries + 1) + 2),
                retryDelay: TimeSpan.FromSeconds(RateLimitBaseDelaySeconds), operationName: "AiStudioWebRateLimit").ConfigureAwait(false);
            writer.TryComplete();
        }
        catch (TimeoutRejectedException ex) { writer.TryWrite(new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.Timeout, ErrorMessage: $"AI Studio turn timed out: {ex.Message}")); writer.TryComplete(); }
        catch (RateLimitRetryException ex) { writer.TryWrite(ex.RateLimitEvent); writer.TryComplete(); }
        catch (Exception ex) { writer.TryComplete(ex); }
    }

    async IAsyncEnumerable<ProviderStreamEvent> PollSingleStreamAttemptAsync(string sessionId, SessionRuntimeState state, int baselineTurnCount, [EnumeratorCancellation] CancellationToken ct)
    {
        Stopwatch deadline = Stopwatch.StartNew();
        string lastThought = string.Empty, lastContent = string.Empty;
        int stableCompletePolls = 0, consecutiveNullSnapshots = 0;
        while (deadline.Elapsed < TimeSpan.FromMinutes(MaxStreamPollMinutes))
        {
            ct.ThrowIfCancellationRequested();
            StreamSnapshotResult? snapshot = await EvaluateJsonAsync<StreamSnapshotResult>(sessionId, AiStudioStreamScripts.BuildReadStreamSnapshotScript(baselineTurnCount, true), ct).ConfigureAwait(false);
            if (snapshot is null)
            {
                if (++consecutiveNullSnapshots >= MaxConsecutiveNullSnapshots) { yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: $"AI Studio returned {consecutiveNullSnapshots} consecutive null stream snapshots."); yield break; }
                await Task.Delay(StreamPollIntervalMs, ct).WaitAsync(ct).ConfigureAwait(false);
                continue;
            }
            consecutiveNullSnapshots = 0;
            bool contentUpdated = false;
            if (!string.IsNullOrEmpty(snapshot.ThoughtText) && !string.Equals(snapshot.ThoughtText, lastThought, StringComparison.Ordinal)) { contentUpdated = true; yield return new ProviderStreamEvent(ProviderStreamEventKind.FullThinkingSnapshot, Text: lastThought = snapshot.ThoughtText); }
            if (!string.IsNullOrEmpty(snapshot.AnswerMarkdown) && !string.Equals(snapshot.AnswerMarkdown, lastContent, StringComparison.Ordinal)) { contentUpdated = true; yield return new ProviderStreamEvent(ProviderStreamEventKind.FullContentSnapshot, Text: lastContent = snapshot.AnswerMarkdown); }
            if (contentUpdated) stableCompletePolls = 0;
            if (string.Equals(snapshot.Status, "waiting_function_call", StringComparison.Ordinal) && snapshot.PendingCalls is { Count: > 0 })
            {
                state.HasPendingToolCards = true;
                foreach (PendingCallItem call in snapshot.PendingCalls)
                {
                    if (string.IsNullOrWhiteSpace(call.Name)) { yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: "AI Studio returned a pending tool call without a tool name."); yield break; }
                    yield return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallRequested, ToolCall: new ToolCallRecord { CallId = string.IsNullOrWhiteSpace(call.TurnId) ? Guid.NewGuid().ToString("N") : call.TurnId, ToolName = call.Name.Trim(), ArgumentsJson = string.IsNullOrWhiteSpace(call.RawArgsText) ? "{}" : call.RawArgsText, Status = ToolExecutionStatus.PendingApproval });
                }
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed, Text: lastContent);
                yield break;
            }
            if (string.Equals(snapshot.Status, "error", StringComparison.Ordinal)) { yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: IsRateLimitText(snapshot.ErrorText) ? ProviderErrorCode.RateLimited : ProviderErrorCode.ProtocolError, ErrorMessage: snapshot.ErrorText ?? "AI Studio reported an error."); yield break; }
            if (string.Equals(snapshot.Status, "completed", StringComparison.Ordinal) && ++stableCompletePolls >= RequiredStableCompletionPolls)
            {
                if (snapshot.TokenCount is int tokens && tokens > 0) yield return new ProviderStreamEvent(ProviderStreamEventKind.Usage, InputTokens: tokens);
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed, Text: lastContent);
                yield break;
            }
            if (!string.Equals(snapshot.Status, "completed", StringComparison.Ordinal)) stableCompletePolls = 0;
            await Task.Delay(StreamPollIntervalMs, ct).WaitAsync(ct).ConfigureAwait(false);
        }

        yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.Timeout, ErrorMessage: "AI Studio response polling timed out.");
    }

    static async Task<int?> TryRestartRateLimitedTurnAsync(string sessionId, string? lastPromptSent, CancellationToken ct)
    {
        SubmitScriptResult? rerun = await EvaluateJsonAsync<SubmitScriptResult>(sessionId, AiStudioStreamScripts.RerunLastModelTurnJs, ct).ConfigureAwait(false);
        if (rerun?.Ok == true) return rerun.TurnsCountBefore;
        if (lastPromptSent is null) return null;
        SubmitScriptResult? resend = await EvaluateJsonAsync<SubmitScriptResult>(sessionId, AiStudioStreamScripts.BuildSendPromptScript(lastPromptSent), ct).ConfigureAwait(false);
        return resend?.Ok == true ? resend.TurnsCountBefore : null;
    }

    static string? ValidateGenerationControlsResult(GenerationControlsResult? result, string? expectedThinking, int? expectedMaxTokens) =>
        result is null ? "Failed to apply AI Studio generation controls: null_or_unparseable_result"
        : result.Ok == false ? $"Failed to apply AI Studio generation controls: {result.Error ?? "controls_apply_failed"}"
        : result.Ok == true ? null
        : expectedThinking is not null && string.IsNullOrWhiteSpace(result.ThinkingLevel) ? $"Failed to apply thinking level '{expectedThinking}' in AI Studio."
        : expectedMaxTokens is not null && string.IsNullOrWhiteSpace(result.MaxOutputTokens) ? $"Failed to apply max output tokens ({expectedMaxTokens}) in AI Studio."
        : string.IsNullOrWhiteSpace(result.Temperature) ? "Failed to apply temperature in AI Studio." : null;

    static int FindLastInputMessageIndex(IReadOnlyList<ChatMessage> messages)
    {
        int index = messages.Count - 1;
        while (index >= 0 && messages[index].Role == ChatRole.Assistant && messages[index].IsStreaming) index--;
        return index;
    }

    static (string Json, List<AttachmentItem> OmittedImages) BuildToolResponsesJson(IReadOnlyList<ChatMessage> messages, int lastInputIndex)
    {
        List<object> responses = []; List<AttachmentItem> omittedImages = [];
        for (int i = lastInputIndex; i >= 0 && messages[i].Role == ChatRole.Tool; i--)
        {
            string resultText = messages[i].Content ?? string.Empty;
            List<AttachmentItem> visuals = [.. messages[i].Attachments.Where(static a => a.IsVisualImage)];
            if (visuals.Count > 0) { omittedImages.AddRange(visuals); resultText = $"{resultText}\n[Note: {visuals.Count} visual image attachment(s) omitted because AI Studio Web function responses accept text only: {string.Join(", ", visuals.Select(static a => a.FileName))}]"; }
            responses.Add(new { result = resultText });
        }
        responses.Reverse(); omittedImages.Reverse();
        return (JsonSerializer.Serialize(responses), omittedImages);
    }

    static async Task<T?> EvaluateJsonAsync<T>(string sessionId, string script, CancellationToken ct)
    {
        string? raw = await AiStudioBrowserBridge.EvaluateScriptAsync(sessionId, script, ct).WaitAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "null", StringComparison.Ordinal)) return default;
        try { return JsonSerializer.Deserialize<T>(raw, JsonOptions); }
        catch (JsonException ex) { Log($"[AiStudioWeb] Failed to parse script result as {typeof(T).Name}: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); return default; }
    }

    void HandleBridgeStatusChanged(AiStudioBridgeStatus status)
    {
        int currentAuth = status.IsAuthenticated ? 1 : 0;
        if (Interlocked.Exchange(ref _lastKnownAuthenticated, currentAuth) == 0 && currentAuth == 1 && Volatile.Read(ref _cachedLiveModels) is null)
            Log("[AiStudioWeb] Auth transitioned false -> true; live model list ready for initial refresh.", isRun: IsLogEnabled);
    }

    static void HandleSessionPromptUrlChanged(string sessionId, string url)
    {
        if (HarnessWorkspaceStore.Shared.ActiveSession is { } active && string.Equals(active.Id, sessionId, StringComparison.Ordinal)) active.AiStudioPromptUrl = url;
        TranscriptStore.Shared.UpdateAiStudioPromptUrl(sessionId, url);
    }
    static string ComputeSha256Hex(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    static bool IsRateLimitText(string? errorText) =>
        !string.IsNullOrWhiteSpace(errorText) &&
        (errorText.Contains("rate limit", StringComparison.OrdinalIgnoreCase) || errorText.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
         errorText.Contains("429", StringComparison.OrdinalIgnoreCase) || errorText.Contains("too many requests", StringComparison.OrdinalIgnoreCase) ||
         errorText.Contains("permission denied", StringComparison.OrdinalIgnoreCase));

    sealed class RateLimitRetryException(ProviderStreamEvent rateLimitEvent) : Exception(rateLimitEvent.ErrorMessage ?? "Rate limited by AI Studio.") { public ProviderStreamEvent RateLimitEvent { get; } = rateLimitEvent; }
    sealed class SessionRuntimeState { public readonly SemaphoreSlim DomLock = new(1, 1); public int BusyFlag; public string? LastToolsHash; public bool HasPendingToolCards; public string? LastModelId; public string? LastSystemPrompt; public string? LastControlsJson; }
    sealed record BasicScriptResult(bool Ok, string? Error);
    sealed record GenerationControlsResult(bool? Ok, string? Error, string? ThinkingLevel, string? MaxOutputTokens, string? Temperature, List<string>? Warnings = null);
    sealed record SubmitScriptResult(bool Ok, string? Error, int TurnsCountBefore, int TurnsCountBeforeSubmit);
    sealed record ChipCountResult(int Count, int AfterCount, bool SpinnerCleared, string? Error);
    sealed record UploadScriptResult(bool Ok, string? Method, int BeforeCount, int AfterCount, bool SpinnerCleared, string? Error);
    sealed record ModelScriptItem(string? Id, string? Title, bool Selected, string? Subtitle = null);
    sealed record ModelListScriptResult(bool Ok, List<ModelScriptItem>? Models, string? Error = null);
    sealed record PendingCallItem(int TurnIndex, string? TurnId, string? Name, string? RawArgsText, string? ParseError);
    sealed record StreamSnapshotResult(string? Status, int TurnsCount, string? ThoughtText, string? AnswerMarkdown, int? TokenCount, List<PendingCallItem>? PendingCalls, string? ErrorText);
}
