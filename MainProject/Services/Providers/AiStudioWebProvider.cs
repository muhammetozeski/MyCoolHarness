using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Platform;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Automates Google AI Studio inside isolated stealth WebView2 session windows with strict attachment-chip
/// upload verification, tool-switch locking, full-snapshot reconciliation, and rate-limit retry backoff.
/// </summary>
public sealed class AiStudioWebProvider : ILlmProvider
{
    const bool IsLogEnabled = true;
    const string ProviderIdentifier = "AiStudioWeb";
    const string ProviderDisplayName = "Google AI Studio (Web)";
    const string NewChatUrl = "https://aistudio.google.com/prompts/new_chat";
    const int DefaultContextWindowTokens = 1_048_576;
    const int Gemini4MaxOutputTokens = 1_048_576;
    const int Gemini3MaxOutputTokens = 65_536;
    const int RequiredStableCompletionPolls = 3;
    const int StreamPollIntervalMs = 150;
    const int MaxStreamPollMinutes = 15;
    const int MaxRateLimitRetries = 2;

    /// <summary>Prompt rule injected exclusively on AI Studio Web turns to avoid missing thought signatures on parallel calls.</summary>
    public const string SingleToolCallRule = "Invoke at most one tool call per response turn.";

    /// <summary>Shared singleton instance.</summary>
    public static readonly AiStudioWebProvider Shared = new();

    static readonly int[] RateLimitBackoffMs = [12_000, 20_000];
    static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };
    static readonly IReadOnlyList<ModelDescriptor> DefaultModels =
    [
        new("gemini-4-neon", "Gemini 4 Neon", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini4MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-4-carbon", "Gemini 4 Carbon", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini4MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-helium", "Gemini Helium", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini4MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-4-hydrogen", "Gemini 4 Hydrogen", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini4MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-3.8-flash", "Gemini 3.8 Flash", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-3.1-pro-preview", "Gemini 3.1 Pro Preview", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true),
        new("gemini-3-flash-preview", "Gemini 3 Flash Preview", LlmProviderKind.AiStudioWeb, DefaultContextWindowTokens, Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true)
    ];

    readonly ConcurrentDictionary<string, SessionRuntimeState> _sessionStates = new(StringComparer.Ordinal);
    IReadOnlyList<ModelDescriptor>? _cachedLiveModels;
    int _lastKnownAuthenticated;
    string _lastActiveSessionId = "default";

    /// <summary>Subscribes to bridge authentication and conversation URL events.</summary>
    public AiStudioWebProvider()
    {
        AiStudioBrowserBridge.StatusChanged += HandleBridgeStatusChanged;
        AiStudioBrowserBridge.SessionPromptUrlChanged += HandleSessionPromptUrlChanged;
    }

    /// <inheritdoc />
    public LlmProviderKind Kind => LlmProviderKind.AiStudioWeb;

    /// <inheritdoc />
    public string ProviderId => ProviderIdentifier;

    /// <inheritdoc />
    public string DisplayName => ProviderDisplayName;

    /// <summary>Validates that composer attachment chips genuinely increased by <paramref name="expectedCount"/> and uploading stopped.</summary>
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
        {
            if (builder.Length > 0) builder.Append('\n');
            builder.Append("[Attached multimodal image #").Append(i + 1).Append(": ").Append(uploadedImages[i].FileName).Append(']');
        }

        return builder.ToString();
    }

    /// <summary>Serializes tool definitions as AI Studio-compatible JSON Schema declarations with lowercase types and no <c>additionalProperties</c>.</summary>
    /// <param name="tools">Tools to serialize.</param>
    /// <returns>JSON array string accepted by AI Studio's Code Editor dialog.</returns>
    public static string BuildSanitizedFunctionDeclarationsJson(IReadOnlyList<ToolDefinition> tools) =>
        GeminiPayloadCompiler.BuildToolsDeclaration(tools)["functionDeclarations"]!.ToJsonString(IndentedJson);

    /// <inheritdoc />
    public async Task<ProviderConnectionStatus> GetStatusAsync(CancellationToken ct = default)
    {
        string sessionId = _lastActiveSessionId;
        AiStudioBridgeStatus status = await AiStudioBrowserBridge.GetStatusAsync(sessionId, ct).ConfigureAwait(false);
        bool isBusy = _sessionStates.TryGetValue(sessionId, out SessionRuntimeState? state) && Volatile.Read(ref state.BusyFlag) == 1;
        ProviderErrorCode code = !status.IsInitialized ? ProviderErrorCode.ServerNotRunning
            : status.IsAuthenticated ? ProviderErrorCode.None : ProviderErrorCode.NotAuthenticated;
        string summary = !status.IsInitialized ? "AI Studio browser host unavailable"
            : status.IsAuthenticated ? "Connected to Google AI Studio" : "Sign in to Google AI Studio";
        return new ProviderConnectionStatus(Kind, status.IsInitialized && status.IsAuthenticated, isBusy, status.IsAuthenticated, summary, status.DiagnosticMessage, code);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(CancellationToken ct = default)
    {
        IReadOnlyList<ModelDescriptor> fallback = Volatile.Read(ref _cachedLiveModels) ?? DefaultModels;
        AiStudioBridgeStatus status = await AiStudioBrowserBridge.GetStatusAsync(_lastActiveSessionId, ct).ConfigureAwait(false);
        if (!status.IsInitialized || !status.IsAuthenticated) return fallback;

        ModelListScriptResult? result = await EvaluateJsonAsync<ModelListScriptResult>(_lastActiveSessionId, AiStudioDomScripts.ListAvailableModelsJs, ct).ConfigureAwait(false);
        if (result?.Ok != true || result.Models is null || result.Models.Count == 0) return fallback;

        List<ModelDescriptor> models = [];
        foreach (ModelScriptItem item in result.Models)
        {
            if (string.IsNullOrWhiteSpace(item.Id)) continue;
            string id = item.Id.Trim();
            bool isGemini4 = id.Contains("gemini-4", StringComparison.OrdinalIgnoreCase) || id.Contains("helium", StringComparison.OrdinalIgnoreCase);
            models.Add(new ModelDescriptor(id, string.IsNullOrWhiteSpace(item.Title) ? id : item.Title.Trim(), LlmProviderKind.AiStudioWeb,
                DefaultContextWindowTokens, isGemini4 ? Gemini4MaxOutputTokens : Gemini3MaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true));
        }

        if (models.Count > 0) Volatile.Write(ref _cachedLiveModels, models);
        return models.Count > 0 ? models : fallback;
    }

    /// <inheritdoc />
    public async Task SyncToolDeclarationsAsync(IReadOnlyList<ToolDefinition> tools, string sessionId, CancellationToken ct = default)
    {
        _lastActiveSessionId = sessionId;
        if (tools is null || tools.Count == 0)
        {
            await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.DisableFunctionCallingJs, ct).ConfigureAwait(false);
            return;
        }

        BasicScriptResult? lockResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.EnsureOnlyFunctionCallingEnabledJs, ct).ConfigureAwait(false);
        if (lockResult?.Ok != true)
            throw new InvalidOperationException($"Failed to enable Function calling exclusively on AI Studio: {lockResult?.Error ?? "unknown_dom_error"}");

        string declarationsJson = BuildSanitizedFunctionDeclarationsJson(tools);
        BasicScriptResult? saveResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.BuildSetFunctionDeclarationsScript(declarationsJson), ct).ConfigureAwait(false);
        if (saveResult?.Ok != true)
            throw new InvalidOperationException($"Failed to save AI Studio function declarations: {saveResult?.Error ?? "unknown_schema_error"}");

        Log($"[AiStudioWeb] Synced {tools.Count} function declarations for session '{sessionId}'.", isRun: IsLogEnabled);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ProviderStreamEvent> StreamTurnAsync(
        ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        string sessionId = request.Session.Id;
        _lastActiveSessionId = sessionId;
        SessionRuntimeState state = _sessionStates.GetOrAdd(sessionId, static _ => new SessionRuntimeState());
        Interlocked.Exchange(ref state.BusyFlag, 1);

        try
        {
            string url = string.IsNullOrWhiteSpace(request.Session.AiStudioPromptUrl) ? NewChatUrl : request.Session.AiStudioPromptUrl;
            AiStudioBridgeStatus bridge = await AiStudioBrowserBridge.EnsureSessionWindowAsync(sessionId, url, request.Session.IsEphemeral, ct).ConfigureAwait(false);
            if (!bridge.IsInitialized || !bridge.IsAuthenticated)
            {
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error,
                    ErrorCode: bridge.IsInitialized ? ProviderErrorCode.NotAuthenticated : ProviderErrorCode.ServerNotRunning,
                    ErrorMessage: string.IsNullOrWhiteSpace(bridge.DiagnosticMessage) ? "AI Studio window is not authenticated." : bridge.DiagnosticMessage);
                yield break;
            }

            string? setupError = await PrepareTurnSurfaceAsync(request, state, ct).ConfigureAwait(false);
            if (setupError is not null)
            {
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: setupError);
                yield break;
            }

            (ProviderStreamEvent? submitError, int baselineTurnCount, string? lastPromptSent) = await SubmitTurnInputAsync(request, state, ct).ConfigureAwait(false);
            if (submitError is not null)
            {
                yield return submitError;
                yield break;
            }

            await foreach (ProviderStreamEvent ev in PollStreamWithRateLimitRetryAsync(sessionId, state, baselineTurnCount, lastPromptSent, ct).ConfigureAwait(false))
                yield return ev;
        }
        finally
        {
            Interlocked.Exchange(ref state.BusyFlag, 0);
        }
    }

    /// <inheritdoc />
    public async Task CancelActiveTurnAsync(string sessionId, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(sessionId))
            await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioStreamScripts.StopGenerationJs, ct).ConfigureAwait(false);
    }

    async Task<(ProviderStreamEvent? Error, int BaselineTurnCount, string? LastPromptSent)> SubmitTurnInputAsync(
        ProviderTurnRequest request,
        SessionRuntimeState state,
        CancellationToken ct)
    {
        string sessionId = request.Session.Id;
        ChatMessage? lastMessage = request.Session.Messages.LastOrDefault();
        if (lastMessage?.Role == ChatRole.Tool && state.HasPendingToolCards)
        {
            string responsesJson = BuildToolResponsesJson(request.Session.Messages);
            SubmitScriptResult? submit = await EvaluateJsonAsync<SubmitScriptResult>(sessionId, AiStudioStreamScripts.BuildSubmitFunctionResponsesScript(responsesJson), ct).ConfigureAwait(false);
            if (submit?.Ok != true)
                return (new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: $"Failed submitting function response: {submit?.Error ?? "unknown_error"}"), 0, null);

            state.HasPendingToolCards = false;
            return (null, submit.TurnsCountBeforeSubmit, null);
        }

        (bool uploadOk, string? uploadError, List<AttachmentItem> uploadedImages) = await UploadTurnAttachmentsAsync(sessionId, lastMessage?.Attachments, ct).ConfigureAwait(false);
        if (!uploadOk)
            return (new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.AttachmentUploadFailed, ErrorMessage: uploadError ?? "Attachment upload verification failed."), 0, null);

        string promptSent = AppendAttachmentMarkers(lastMessage?.Content ?? string.Empty, uploadedImages);
        SubmitScriptResult? sendResult = await EvaluateJsonAsync<SubmitScriptResult>(sessionId, AiStudioStreamScripts.BuildSendPromptScript(promptSent), ct).ConfigureAwait(false);
        if (sendResult?.Ok != true)
            return (new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: $"Failed sending prompt to AI Studio: {sendResult?.Error ?? "unknown_error"}"), 0, null);

        return (null, sendResult.TurnsCountBefore, promptSent);
    }

    async Task<string?> PrepareTurnSurfaceAsync(ProviderTurnRequest request, SessionRuntimeState state, CancellationToken ct)
    {
        string sessionId = request.Session.Id;
        await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.DismissBlockingOverlaysJs, ct).ConfigureAwait(false);

        if (!string.Equals(state.LastModelId, request.ActiveModelId, StringComparison.OrdinalIgnoreCase))
        {
            BasicScriptResult? modelResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.BuildSelectModelScript(request.ActiveModelId), ct).ConfigureAwait(false);
            if (modelResult?.Ok == true) state.LastModelId = request.ActiveModelId;
            else Log($"[AiStudioWeb] Model selection warning for '{request.ActiveModelId}': {modelResult?.Error ?? "mismatch"}", LogLevel.Warning, isRun: IsLogEnabled);
        }

        string effectiveSystemPrompt = request.SystemPrompt.Contains(SingleToolCallRule, StringComparison.OrdinalIgnoreCase)
            ? request.SystemPrompt : $"{request.SystemPrompt.TrimEnd()}\n\n{SingleToolCallRule}";
        if (!string.Equals(state.LastSystemPrompt, effectiveSystemPrompt, StringComparison.Ordinal))
        {
            BasicScriptResult? sysResult = await EvaluateJsonAsync<BasicScriptResult>(sessionId, AiStudioDomScripts.BuildSetSystemInstructionsScript(effectiveSystemPrompt), ct).ConfigureAwait(false);
            if (sysResult?.Ok == true) state.LastSystemPrompt = effectiveSystemPrompt;
        }

        string thinkingText = request.ThinkingLevel.ToString();
        string controlsJson = JsonSerializer.Serialize(new { thinkingLevel = thinkingText == "Off" ? null : thinkingText, maxOutputTokens = request.MaxOutputTokens > 0 ? request.MaxOutputTokens : (int?)null, temperature = request.Temperature });
        await AiStudioBrowserBridge.EvaluateScriptAsync(sessionId, AiStudioDomScripts.BuildApplyGenerationControlsScript(controlsJson), ct).ConfigureAwait(false);

        if (!state.ToolsSynced || state.LastToolCount != request.Tools.Count)
        {
            try
            {
                await SyncToolDeclarationsAsync(request.Tools, sessionId, ct).ConfigureAwait(false);
                state.ToolsSynced = true;
                state.LastToolCount = request.Tools.Count;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        return null;
    }

    async Task<(bool Succeeded, string? ErrorMessage, List<AttachmentItem> UploadedImages)> UploadTurnAttachmentsAsync(
        string sessionId,
        IReadOnlyList<AttachmentItem>? attachments,
        CancellationToken ct)
    {
        List<AttachmentItem> uploadedImages = [];
        if (attachments is null || attachments.Count == 0) return (true, null, uploadedImages);

        List<AttachmentItem> diskItems = [.. attachments.Where(static a => !a.StoragePath.StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal))];
        List<AttachmentItem> ramItems = [.. attachments.Where(static a => a.StoragePath.StartsWith(AppConstants.EphemeralAttachmentPrefix, StringComparison.Ordinal))];

        if (diskItems.Count > 0)
        {
            (bool ok, string? error) = await UploadDiskBatchWithVerificationAsync(sessionId, diskItems, ct).ConfigureAwait(false);
            if (!ok) return (false, error, uploadedImages);
        }

        if (ramItems.Count > 0)
        {
            (bool ok, string? error) = await UploadInMemoryBatchWithVerificationAsync(sessionId, ramItems, ct).ConfigureAwait(false);
            if (!ok) return (false, error, uploadedImages);
        }

        uploadedImages.AddRange(attachments.Where(static item => item.IsVisualImage));
        return (true, null, uploadedImages);
    }

    async Task<(bool Succeeded, string? ErrorMessage)> UploadDiskBatchWithVerificationAsync(string sessionId, List<AttachmentItem> diskItems, CancellationToken ct)
    {
        string[] paths = [.. diskItems.Select(static item => item.StoragePath)];
        foreach (string path in paths)
            if (!File.Exists(path)) return (false, $"Attachment file not found on disk: '{path}'.");

        int beforeCount = (await EvaluateJsonAsync<ChipCountResult>(sessionId, AiStudioDomScripts.CountPromptAttachmentsJs, ct).ConfigureAwait(false))?.Count ?? 0;
        AiStudioFileUploadResult cdpResult = await AiStudioBrowserBridge.UploadDiskFilesAsync(sessionId, paths, ct).ConfigureAwait(false);
        if (cdpResult.Succeeded)
        {
            ChipCountResult? verify = await EvaluateJsonAsync<ChipCountResult>(sessionId, AiStudioDomScripts.BuildVerifyAttachmentsScript(beforeCount, diskItems.Count), ct).ConfigureAwait(false);
            if (verify is not null && VerifyAttachmentUploadResult(beforeCount, verify.AfterCount, diskItems.Count, verify.SpinnerCleared))
                return (true, null);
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
            int beforeCount = (await EvaluateJsonAsync<ChipCountResult>(sessionId, AiStudioDomScripts.CountPromptAttachmentsJs, ct).ConfigureAwait(false))?.Count ?? 0;
            UploadScriptResult? upload = await EvaluateJsonAsync<UploadScriptResult>(sessionId, AiStudioDomScripts.BuildInMemoryUploadScript(payloadJson, usePasteDrop), ct).ConfigureAwait(false);
            if (upload is not null && VerifyAttachmentUploadResult(upload.BeforeCount, upload.AfterCount, items.Count, upload.SpinnerCleared))
                return (true, null);

            ChipCountResult? verify = await EvaluateJsonAsync<ChipCountResult>(sessionId, AiStudioDomScripts.BuildVerifyAttachmentsScript(beforeCount, items.Count), ct).ConfigureAwait(false);
            if (verify is not null && VerifyAttachmentUploadResult(beforeCount, verify.AfterCount, items.Count, verify.SpinnerCleared))
                return (true, null);

            lastError = verify?.Error ?? upload?.Error ?? lastError;
        }

        Log($"[AiStudioWeb] Attachment upload verification failed for session '{sessionId}': {lastError}", LogLevel.Error, isRun: IsLogEnabled);
        return (false, $"Failed to attach {items.Count} file(s) in AI Studio composer ({lastError}). Prompt was not sent.");
    }

    async IAsyncEnumerable<ProviderStreamEvent> PollStreamWithRateLimitRetryAsync(
        string sessionId,
        SessionRuntimeState state,
        int baselineTurnCount,
        string? lastPromptSent,
        [EnumeratorCancellation] CancellationToken ct)
    {
        int currentBaseline = baselineTurnCount;
        for (int attempt = 0; attempt <= MaxRateLimitRetries; attempt++)
        {
            ProviderStreamEvent? pendingRateLimit = null;
            await foreach (ProviderStreamEvent ev in PollSingleStreamAttemptAsync(sessionId, state, currentBaseline, ct).ConfigureAwait(false))
            {
                if (ev.Kind == ProviderStreamEventKind.Error && ev.ErrorCode == ProviderErrorCode.RateLimited && attempt < MaxRateLimitRetries)
                {
                    pendingRateLimit = ev;
                    break;
                }

                yield return ev;
            }

            if (pendingRateLimit is null) yield break;
            int delayMs = RateLimitBackoffMs[Math.Min(attempt, RateLimitBackoffMs.Length - 1)];
            Log($"[AiStudioWeb] Rate limited; waiting {delayMs} ms before retry {attempt + 1}/{MaxRateLimitRetries}.", LogLevel.Warning, isRun: IsLogEnabled);
            await Task.Delay(delayMs, ct).ConfigureAwait(false);

            SubmitScriptResult? rerun = await EvaluateJsonAsync<SubmitScriptResult>(sessionId, AiStudioStreamScripts.RerunLastModelTurnJs, ct).ConfigureAwait(false);
            if (rerun?.Ok == true) { currentBaseline = rerun.TurnsCountBefore; continue; }

            if (lastPromptSent is not null)
            {
                SubmitScriptResult? resend = await EvaluateJsonAsync<SubmitScriptResult>(sessionId, AiStudioStreamScripts.BuildSendPromptScript(lastPromptSent), ct).ConfigureAwait(false);
                if (resend?.Ok == true) { currentBaseline = resend.TurnsCountBefore; continue; }
            }

            yield return pendingRateLimit;
            yield break;
        }
    }

    async IAsyncEnumerable<ProviderStreamEvent> PollSingleStreamAttemptAsync(
        string sessionId,
        SessionRuntimeState state,
        int baselineTurnCount,
        [EnumeratorCancellation] CancellationToken ct)
    {
        Stopwatch deadline = Stopwatch.StartNew();
        string lastThought = string.Empty;
        string lastContent = string.Empty;
        int stableCompletePolls = 0;

        while (deadline.Elapsed < TimeSpan.FromMinutes(MaxStreamPollMinutes))
        {
            ct.ThrowIfCancellationRequested();
            StreamSnapshotResult? snapshot = await EvaluateJsonAsync<StreamSnapshotResult>(sessionId, AiStudioStreamScripts.BuildReadStreamSnapshotScript(baselineTurnCount, true), ct).ConfigureAwait(false);
            if (snapshot is null) { await Task.Delay(StreamPollIntervalMs, ct).ConfigureAwait(false); continue; }

            if (!string.IsNullOrEmpty(snapshot.ThoughtText) && !string.Equals(snapshot.ThoughtText, lastThought, StringComparison.Ordinal))
            {
                lastThought = snapshot.ThoughtText;
                yield return new ProviderStreamEvent(ProviderStreamEventKind.FullThinkingSnapshot, Text: lastThought);
            }

            if (!string.IsNullOrEmpty(snapshot.AnswerMarkdown) && !string.Equals(snapshot.AnswerMarkdown, lastContent, StringComparison.Ordinal))
            {
                lastContent = snapshot.AnswerMarkdown;
                yield return new ProviderStreamEvent(ProviderStreamEventKind.FullContentSnapshot, Text: lastContent);
            }

            if (string.Equals(snapshot.Status, "waiting_function_call", StringComparison.Ordinal) && snapshot.PendingCalls is { Count: > 0 })
            {
                state.HasPendingToolCards = true;
                foreach (PendingCallItem call in snapshot.PendingCalls)
                {
                    yield return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallRequested, ToolCall: new ToolCallRecord
                    {
                        CallId = string.IsNullOrWhiteSpace(call.TurnId) ? Guid.NewGuid().ToString("N") : call.TurnId,
                        ToolName = call.Name,
                        ArgumentsJson = string.IsNullOrWhiteSpace(call.RawArgsText) ? "{}" : call.RawArgsText,
                        Status = ToolExecutionStatus.PendingApproval
                    });
                }

                yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed, Text: lastContent);
                yield break;
            }

            if (string.Equals(snapshot.Status, "error", StringComparison.Ordinal))
            {
                ProviderErrorCode code = IsRateLimitText(snapshot.ErrorText) ? ProviderErrorCode.RateLimited : ProviderErrorCode.ProtocolError;
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: code, ErrorMessage: snapshot.ErrorText ?? "AI Studio reported an error.");
                yield break;
            }

            if (string.Equals(snapshot.Status, "completed", StringComparison.Ordinal) && ++stableCompletePolls >= RequiredStableCompletionPolls)
            {
                if (snapshot.TokenCount is int tokens && tokens > 0)
                    yield return new ProviderStreamEvent(ProviderStreamEventKind.Usage, InputTokens: tokens);
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed, Text: lastContent);
                yield break;
            }

            if (!string.Equals(snapshot.Status, "completed", StringComparison.Ordinal)) stableCompletePolls = 0;
            await Task.Delay(StreamPollIntervalMs, ct).ConfigureAwait(false);
        }

        yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.Timeout, ErrorMessage: "AI Studio response polling timed out.");
    }

    static string BuildToolResponsesJson(IReadOnlyList<ChatMessage> messages)
    {
        List<object> responses = [];
        for (int i = messages.Count - 1; i >= 0 && messages[i].Role == ChatRole.Tool; i--)
            responses.Add(new { result = messages[i].Content });
        responses.Reverse();
        return JsonSerializer.Serialize(responses);
    }

    static async Task<T?> EvaluateJsonAsync<T>(string sessionId, string script, CancellationToken ct)
    {
        string? raw = await AiStudioBrowserBridge.EvaluateScriptAsync(sessionId, script, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw) || string.Equals(raw, "null", StringComparison.Ordinal)) return default;
        try { return JsonSerializer.Deserialize<T>(raw, JsonOptions); }
        catch (JsonException ex)
        {
            Log($"[AiStudioWeb] Failed to parse script result as {typeof(T).Name}: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return default;
        }
    }

    void HandleBridgeStatusChanged(AiStudioBridgeStatus status)
    {
        int currentAuth = status.IsAuthenticated ? 1 : 0;
        if (Interlocked.Exchange(ref _lastKnownAuthenticated, currentAuth) == 0 && currentAuth == 1)
        {
            Volatile.Write(ref _cachedLiveModels, null);
            Log("[AiStudioWeb] Auth transitioned false -> true; cleared cached live model list.", isRun: IsLogEnabled);
        }
    }

    static void HandleSessionPromptUrlChanged(string sessionId, string url) =>
        TranscriptStore.Shared.UpdateAiStudioPromptUrl(sessionId, url);

    static bool IsRateLimitText(string? errorText) =>
        !string.IsNullOrWhiteSpace(errorText) &&
        (errorText.Contains("rate limit", StringComparison.OrdinalIgnoreCase) || errorText.Contains("quota", StringComparison.OrdinalIgnoreCase) ||
         errorText.Contains("429", StringComparison.OrdinalIgnoreCase) || errorText.Contains("too many requests", StringComparison.OrdinalIgnoreCase));

    sealed class SessionRuntimeState
    {
        public int BusyFlag;
        public bool ToolsSynced;
        public int LastToolCount;
        public bool HasPendingToolCards;
        public string? LastModelId;
        public string? LastSystemPrompt;
    }

    sealed record BasicScriptResult(bool Ok, string? Error);
    sealed record SubmitScriptResult(bool Ok, string? Error, int TurnsCountBefore, int TurnsCountBeforeSubmit);
    sealed record ChipCountResult(int Count, int AfterCount, bool SpinnerCleared, string? Error);
    sealed record UploadScriptResult(bool Ok, string? Method, int BeforeCount, int AfterCount, bool SpinnerCleared, string? Error);
    sealed record ModelScriptItem(string? Id, string? Title, bool Selected);
    sealed record ModelListScriptResult(bool Ok, List<ModelScriptItem>? Models);
    sealed record PendingCallItem(int TurnIndex, string? TurnId, string Name, string RawArgsText, string? ParseError);
    sealed record StreamSnapshotResult(string Status, int TurnsCount, string ThoughtText, string AnswerMarkdown, int? TokenCount, List<PendingCallItem>? PendingCalls, string? ErrorText);
}
