using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Transcript;
using Polly.Timeout;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Streams OpenAI-compatible chat completions, reasoning traces, native tool calls, multimodal vision payloads,
/// and KV-cache reuse usage stats from a locally managed <c>llama-server.exe</c> instance.
/// </summary>
public sealed class LlamaCppProvider : ILlmProvider
{
    const bool IsLogEnabled = true;
    const string ProviderIdentifier = "LlamaCpp";
    const string ProviderDisplayName = "Local GGUF (llama.cpp)";
    const int StreamStartRetryCount = 2;

    /// <summary>Shared singleton instance.</summary>
    public static readonly LlamaCppProvider Shared = new();

    static readonly HttpClient SharedHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    readonly ConcurrentDictionary<string, ActiveTurnHandle> _activeTurnTokens = new(StringComparer.Ordinal);
    int _activeRequestCount;

    /// <inheritdoc />
    public LlmProviderKind Kind => LlmProviderKind.LlamaCpp;
    /// <inheritdoc />
    public string ProviderId => ProviderIdentifier;
    /// <inheritdoc />
    public string DisplayName => ProviderDisplayName;
    /// <summary>Compiles an OpenAI-compatible <c>/v1/chat/completions</c> JSON body with KV slot pinning (<c>id_slot: 0</c>, <c>cache_prompt: true</c>) and vision checks.</summary>
    /// <param name="request">Turn request inputs.</param>
    /// <param name="serverSupportsVision">Whether the active local server loaded a vision projector (<c>modalities.vision</c> / <c>mmproj</c>).</param>
    /// <param name="attachmentReader">Optional delegate supplying Base64 bytes and MIME type; defaults to <see cref="SessionAttachmentService.Shared"/>.</param>
    /// <param name="errorCode">Structured error code returned when compilation fails.</param>
    /// <param name="errorMessage">Diagnostic message describing why compilation failed.</param>
    /// <returns>Compiled request JSON object, or null when inputs are invalid, vision is unsupported, or an attachment cannot be read.</returns>
    public static JsonObject? BuildChatCompletionPayload(
        ProviderTurnRequest request, bool serverSupportsVision,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)>? attachmentReader,
        out ProviderErrorCode errorCode, out string errorMessage) =>
        BuildChatCompletionPayload(request, serverSupportsVision, serverSupportsReasoningEffort: false, attachmentReader, out errorCode, out errorMessage);
    /// <summary>Compiles an OpenAI-compatible <c>/v1/chat/completions</c> JSON body with KV slot pinning, vision checks, and capability-gated <c>reasoning_effort</c>.</summary>
    /// <param name="request">Turn request inputs.</param>
    /// <param name="serverSupportsVision">Whether the active local server loaded a vision projector (<c>modalities.vision</c> / <c>mmproj</c>).</param>
    /// <param name="serverSupportsReasoningEffort">Whether the active server chat template accepts <c>reasoning_effort</c>.</param>
    /// <param name="attachmentReader">Optional delegate supplying Base64 bytes and MIME type; defaults to <see cref="SessionAttachmentService.Shared"/>.</param>
    /// <param name="errorCode">Structured error code returned when compilation fails.</param>
    /// <param name="errorMessage">Diagnostic message describing why compilation failed.</param>
    /// <returns>Compiled request JSON object, or null when inputs are invalid, vision is unsupported, or an attachment cannot be read.</returns>
    public static JsonObject? BuildChatCompletionPayload(
        ProviderTurnRequest request, bool serverSupportsVision, bool serverSupportsReasoningEffort,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)>? attachmentReader,
        out ProviderErrorCode errorCode, out string errorMessage)
    {
        ArgumentNullException.ThrowIfNull(request);
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;
        if (request.Session is null) { errorCode = ProviderErrorCode.ProtocolError; errorMessage = "Turn request session is null."; return null; }
        string? modelName = string.IsNullOrWhiteSpace(request.ActiveModelId) ? null : Path.GetFileNameWithoutExtension(request.ActiveModelId);
        if (string.IsNullOrWhiteSpace(modelName)) { errorCode = ProviderErrorCode.ProtocolError; errorMessage = "Local GGUF model ID is missing or invalid."; return null; }

        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment = attachmentReader ?? ReadAttachmentFromService;
        JsonArray messages = [];
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt)) messages.Add(new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt.Trim() });
        foreach (ChatMessage message in request.Session.Messages ?? [])
            if (!TryAppendMessage(messages, message, serverSupportsVision, readAttachment, out errorCode, out errorMessage)) return null;

        JsonObject payload = new()
        {
            ["model"] = modelName, ["messages"] = messages, ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["id_slot"] = 0, ["cache_prompt"] = true, ["temperature"] = request.Temperature
        };
        if (request.MaxOutputTokens > 0) payload["max_tokens"] = request.MaxOutputTokens;
        IReadOnlyList<ToolDefinition> tools = request.Tools ?? [];
        if (tools.Count > 0) payload["tools"] = BuildOpenAiTools(tools);
        if (serverSupportsReasoningEffort && MapReasoningEffort(request.ThinkingLevel) is { } effort) payload["reasoning_effort"] = effort;
        return payload;
    }

    /// <inheritdoc />
    public async Task<ProviderConnectionStatus> GetStatusAsync(CancellationToken ct = default)
    {
        bool isBusy = Volatile.Read(ref _activeRequestCount) > 0 || LlamaServerProcessManager.Shared.IsStarting;
        if (await LlamaServerProcessManager.Shared.CheckHealthAsync(ct).WaitAsync(ct).ConfigureAwait(false))
        {
            LlamaServerCapabilities? caps = LlamaServerProcessManager.Shared.CurrentCapabilities;
            string visionLabel = caps?.SupportsVision == true ? "vision enabled" : "text-only";
            string backend = string.IsNullOrWhiteSpace(LlamaServerProcessManager.Shared.ActiveBackendSummary)
                ? visionLabel : $"{LlamaServerProcessManager.Shared.ActiveBackendSummary}, {visionLabel}";
            return new ProviderConnectionStatus(Kind, true, isBusy, true, "llama-server ready", $"{LlamaServerProcessManager.GetBaseUrl()} ({backend})");
        }

        IReadOnlyList<ModelDescriptor> models = LlamaServerProcessManager.ScanLocalGgufModels();
        bool hasExecutable = LlamaServerProcessManager.ResolveExecutablePath() is not null;
        string detail = !hasExecutable ? "Configure a valid llama-server.exe path in Settings."
            : models.Count == 0 ? "Configure a GGUF models folder or file in Settings."
            : $"Server stopped; {models.Count} local GGUF model(s) ready to launch.";

        return new ProviderConnectionStatus(Kind, hasExecutable && models.Count > 0, isBusy, true,
            hasExecutable && models.Count > 0 ? "llama-server idle (auto-starts)" : "llama-server unavailable", detail,
            hasExecutable && models.Count > 0 ? ProviderErrorCode.None : ProviderErrorCode.ServerNotRunning);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(CancellationToken ct = default) =>
        Task.FromResult(LlamaServerProcessManager.ScanLocalGgufModels());

    /// <inheritdoc />
    public Task SyncToolDeclarationsAsync(IReadOnlyList<ToolDefinition> tools, string sessionId, CancellationToken ct = default) =>
        Task.CompletedTask;

    /// <inheritdoc />
    public async IAsyncEnumerable<ProviderStreamEvent> StreamTurnAsync(
        ProviderTurnRequest request,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Session is null || string.IsNullOrWhiteSpace(request.Session.Id))
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: "Local llama.cpp turn session ID is missing.");
            yield break;
        }
        if (string.IsNullOrWhiteSpace(request.ActiveModelId))
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: "Local GGUF model ID is missing.");
            yield break;
        }

        using ActiveTurnHandle turnHandle = new(CancellationTokenSource.CreateLinkedTokenSource(ct));
        _activeTurnTokens[request.Session.Id] = turnHandle;
        Interlocked.Increment(ref _activeRequestCount);
        HttpResponseMessage? response = null;
        try
        {
            (bool ready, LlamaServerCapabilities? caps, string? startError) = await LlamaServerProcessManager.Shared
                .EnsureServerRunningAsync(request.ActiveModelId, turnHandle.Token).WaitAsync(turnHandle.Token).ConfigureAwait(false);
            if (!ready)
            {
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ServerNotRunning, ErrorMessage: startError ?? "llama-server could not be started.");
                yield break;
            }

            JsonObject? payload = BuildChatCompletionPayload(
                request, caps?.SupportsVision == true, caps?.SupportsReasoningEffort == true, null,
                out ProviderErrorCode compileError, out string compileMessage);
            if (payload is null)
            {
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: compileError, ErrorMessage: compileMessage);
                yield break;
            }

            string url = $"{LlamaServerProcessManager.GetBaseUrl()}/v1/chat/completions";
            string bodyJson = payload.ToJsonString();
            ProviderStreamEvent? startupError = null;
            try { response = await SendCompletionRequestAsync(url, bodyJson, turnHandle.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (turnHandle.Token.IsCancellationRequested)
            {
                startupError = new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.Canceled, ErrorMessage: "Local generation canceled.");
            }
            catch (Exception ex)
            {
                startupError = new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ClassifyException(ex), ErrorMessage: ex.Message);
            }

            if (startupError is not null || response is null)
            {
                yield return startupError ?? new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.NetworkError, ErrorMessage: "Empty response from llama-server.");
                yield break;
            }

            await foreach (ProviderStreamEvent ev in ReadSseEventsAsync(response, turnHandle.Token).ConfigureAwait(false))
                yield return ev;
        }
        finally
        {
            response?.Dispose();
            _activeTurnTokens.TryRemove(new KeyValuePair<string, ActiveTurnHandle>(request.Session.Id, turnHandle));
            Interlocked.Decrement(ref _activeRequestCount);
        }
    }

    /// <inheritdoc />
    public Task CancelActiveTurnAsync(string sessionId, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(sessionId) && _activeTurnTokens.TryGetValue(sessionId, out ActiveTurnHandle? handle))
            handle.TryCancel();
        return Task.CompletedTask;
    }

    static string? MapReasoningEffort(ThinkingLevel level) => level switch
    {
        ThinkingLevel.XHigh => "high",
        ThinkingLevel.High => "high",
        ThinkingLevel.Medium => "medium",
        ThinkingLevel.Low => "low",
        _ => null
    };

    static Task<HttpResponseMessage> SendCompletionRequestAsync(string url, string bodyJson, CancellationToken ct) =>
        Resilience.ExecuteResilientlyAsync(
            async attemptToken =>
            {
                using HttpRequestMessage req = new(HttpMethod.Post, url) { Content = new StringContent(bodyJson, Encoding.UTF8, "application/json") };
                HttpResponseMessage response = await SharedHttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, attemptToken).WaitAsync(attemptToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return response;
                HttpStatusCode statusCode = response.StatusCode;
                string errorBody = await response.Content.ReadAsStringAsync(attemptToken).WaitAsync(attemptToken).ConfigureAwait(false);
                response.Dispose();
                throw new HttpRequestException($"llama-server HTTP {(int)statusCode}: {errorBody}", null, statusCode);
            },
            shouldRetry: static ex => ex is HttpRequestException http &&
                (http.StatusCode is null or HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout),
            cancellationToken: ct, retryCount: StreamStartRetryCount,
            attemptTimeout: TimeSpan.FromSeconds(45), totalTimeout: TimeSpan.FromSeconds(150),
            operationName: nameof(SendCompletionRequestAsync));

    static async IAsyncEnumerable<ProviderStreamEvent> ReadSseEventsAsync(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        using StreamReader reader = new(stream, Encoding.UTF8);

        Dictionary<int, ToolCallAccumulator> pendingCalls = [];
        ThinkTagStreamSanitizer sanitizer = new();
        int inputTokens = 0, outputTokens = 0, cacheHitTokens = 0;
        bool hasUsage = false;

        while (await reader.ReadLineAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string data = line[5..].Trim();
            if (data.Length == 0 || string.Equals(data, "[DONE]", StringComparison.Ordinal)) continue;

            foreach (ProviderStreamEvent ev in ParseSseChunk(data, pendingCalls, sanitizer, ref inputTokens, ref outputTokens, ref cacheHitTokens, ref hasUsage))
            {
                yield return ev;
                if (ev.Kind == ProviderStreamEventKind.Error) yield break;
            }
        }

        List<ProviderStreamEvent> flushed = [];
        sanitizer.Flush(flushed);
        foreach (ProviderStreamEvent ev in flushed) yield return ev;

        foreach (ToolCallAccumulator acc in pendingCalls.OrderBy(static pair => pair.Key).Select(static pair => pair.Value))
        {
            if (string.IsNullOrWhiteSpace(acc.Name)) continue;
            yield return new ProviderStreamEvent(ProviderStreamEventKind.ToolCallRequested, ToolCall: new ToolCallRecord
            {
                CallId = string.IsNullOrWhiteSpace(acc.CallId) ? Guid.NewGuid().ToString("N") : acc.CallId,
                ToolName = acc.Name,
                ArgumentsJson = acc.Arguments.Length == 0 ? "{}" : acc.Arguments.ToString(),
                Status = ToolExecutionStatus.PendingApproval
            });
        }

        if (hasUsage)
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Usage, InputTokens: inputTokens, OutputTokens: outputTokens, CacheHitTokens: cacheHitTokens);
        yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed);
    }

    static List<ProviderStreamEvent> ParseSseChunk(
        string json,
        Dictionary<int, ToolCallAccumulator> pendingCalls,
        ThinkTagStreamSanitizer sanitizer,
        ref int inputTokens,
        ref int outputTokens,
        ref int cacheHitTokens,
        ref bool hasUsage)
    {
        List<ProviderStreamEvent> events = [];
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException ex)
        {
            Log($"[LlamaCpp] Skipped malformed SSE chunk: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return events;
        }

        if (root?["error"] is { } errorNode)
        {
            string message = errorNode is JsonObject errObj ? TryReadString(errObj, "message") ?? errObj.ToJsonString() : TryReadString(errorNode) ?? errorNode.ToJsonString();
            events.Add(new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: message));
            return events;
        }
        if (root?["usage"] is JsonObject usage) { inputTokens = ReadInt(usage, "prompt_tokens", inputTokens); outputTokens = ReadInt(usage, "completion_tokens", outputTokens); hasUsage = true; }
        if (root?["timings"] is JsonObject timings) { cacheHitTokens = ReadInt(timings, "cache_n", cacheHitTokens); hasUsage = true; }
        if (root?["choices"] is not JsonArray choices || choices.Count == 0 || choices[0]?["delta"] is not JsonObject delta) return events;

        if (TryReadString(delta, "reasoning_content") is { Length: > 0 } reasoning)
            events.Add(new ProviderStreamEvent(ProviderStreamEventKind.ThinkingDelta, Text: reasoning));
        if (TryReadString(delta, "content") is { Length: > 0 } text)
            sanitizer.AppendContent(text, events);

        if (delta["tool_calls"] is JsonArray toolCalls)
        {
            foreach (JsonNode? callNode in toolCalls)
            {
                if (callNode is not JsonObject callObj) continue;
                int index = ReadInt(callObj, "index", 0);
                if (!pendingCalls.TryGetValue(index, out ToolCallAccumulator? acc)) pendingCalls[index] = acc = new ToolCallAccumulator();
                if (TryReadString(callObj, "id") is { Length: > 0 } id) acc.CallId = id;
                if (callObj["function"] is JsonObject fnObj)
                {
                    if (TryReadString(fnObj, "name") is { Length: > 0 } name) acc.Name = name;
                    if (TryReadString(fnObj, "arguments") is { Length: > 0 } argsPart) acc.Arguments.Append(argsPart);
                }
            }
        }
        return events;
    }

    static bool TryAppendMessage(
        JsonArray messages, ChatMessage message, bool serverSupportsVision,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out ProviderErrorCode errorCode, out string errorMessage)
    {
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;
        string content = message.Content ?? string.Empty;
        IReadOnlyList<AttachmentItem> attachments = message.Attachments ?? [];
        IReadOnlyList<ToolCallRecord> toolCalls = message.ToolCalls ?? [];

        switch (message.Role)
        {
            case ChatRole.System:
                messages.Add(new JsonObject { ["role"] = "system", ["content"] = content });
                return true;
            case ChatRole.Assistant:
                JsonObject assistant = new() { ["role"] = "assistant", ["content"] = content };
                if (toolCalls.Count > 0)
                {
                    JsonArray callsArray = [];
                    foreach (ToolCallRecord call in toolCalls)
                    {
                        if (call is null) continue;
                        callsArray.Add(new JsonObject
                        {
                            ["id"] = call.CallId ?? string.Empty, ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = call.ToolName ?? string.Empty, ["arguments"] = call.ArgumentsJson ?? "{}" }
                        });
                    }
                    assistant["tool_calls"] = callsArray;
                }
                messages.Add(assistant);
                return true;
            case ChatRole.Tool:
                messages.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = toolCalls.FirstOrDefault(static c => c is not null)?.CallId ?? "call_0", ["content"] = content });
                return attachments.Count == 0 || TryAppendMultimodalUserMessage(messages, "Attached tool image:", attachments, serverSupportsVision, readAttachment, out errorCode, out errorMessage);
            case ChatRole.User:
                if (attachments.Count == 0) { messages.Add(new JsonObject { ["role"] = "user", ["content"] = content }); return true; }
                return TryAppendMultimodalUserMessage(messages, content, attachments, serverSupportsVision, readAttachment, out errorCode, out errorMessage);
            default:
                return true;
        }
    }

    static bool TryAppendMultimodalUserMessage(
        JsonArray messages, string text, IReadOnlyList<AttachmentItem> attachments, bool serverSupportsVision,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out ProviderErrorCode errorCode, out string errorMessage)
    {
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;
        if (attachments.Any(static item => item is not null && item.IsVisualImage) && !serverSupportsVision)
        {
            errorCode = ProviderErrorCode.VisionNotSupported;
            errorMessage = "Active local GGUF model has no vision/mmproj support for image attachments. Configure an mmproj file or select a vision-capable model.";
            return false;
        }
        JsonArray contentArray = [];
        if (!string.IsNullOrEmpty(text)) contentArray.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        foreach (AttachmentItem item in attachments)
        {
            if (item is null) continue;
            if (!item.IsVisualImage) { contentArray.Add(new JsonObject { ["type"] = "text", ["text"] = $"[Attached file: {item.FileName} ({item.MimeType})]" }); continue; }
            (bool ok, string base64, string mimeType) = readAttachment(item);
            if (!ok || string.IsNullOrWhiteSpace(base64)) { errorCode = ProviderErrorCode.AttachmentUploadFailed; errorMessage = $"Failed to read image attachment '{item.FileName}' for llama.cpp vision request."; return false; }
            string resolvedMime = string.IsNullOrWhiteSpace(mimeType) ? item.MimeType : mimeType;
            contentArray.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = $"data:{resolvedMime};base64,{base64}" } });
        }
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = contentArray });
        return true;
    }

    static JsonArray BuildOpenAiTools(IReadOnlyList<ToolDefinition> tools)
    {
        JsonArray result = [];
        foreach (ToolDefinition tool in tools)
        {
            if (tool is null) continue;
            JsonObject properties = [];
            JsonArray required = [];
            foreach (ToolParameterSchema param in tool.Parameters ?? [])
            {
                if (param is null || string.IsNullOrWhiteSpace(param.Name)) continue;
                JsonObject prop = new() { ["type"] = GeminiPayloadCompiler.NormalizeSchemaType(param.JsonType), ["description"] = param.Description ?? string.Empty };
                if (string.Equals(param.JsonType, "array", StringComparison.OrdinalIgnoreCase))
                    prop["items"] = new JsonObject { ["type"] = GeminiPayloadCompiler.NormalizeSchemaType(param.ArrayItemType ?? "string") };
                if (param.EnumValues is { Count: > 0 }) { JsonArray values = []; foreach (string value in param.EnumValues) values.Add(value); prop["enum"] = values; }
                properties[param.Name] = prop;
                if (param.IsRequired) required.Add(param.Name);
            }
            JsonObject schema = new() { ["type"] = "object", ["properties"] = properties };
            if (required.Count > 0) schema["required"] = required;
            result.Add(new JsonObject { ["type"] = "function", ["function"] = new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description ?? string.Empty, ["parameters"] = schema } });
        }
        return result;
    }

    static ProviderErrorCode ClassifyException(Exception ex) => ex switch
    {
        OperationCanceledException => ProviderErrorCode.Canceled,
        TimeoutRejectedException or TimeoutException => ProviderErrorCode.Timeout,
        HttpRequestException http when http.StatusCode is not null and not HttpStatusCode.ServiceUnavailable and not HttpStatusCode.BadGateway and not HttpStatusCode.GatewayTimeout => ProviderErrorCode.ProtocolError,
        _ => ProviderErrorCode.NetworkError
    };

    static (bool Ok, string Base64, string MimeType) ReadAttachmentFromService(AttachmentItem item) =>
        SessionAttachmentService.Shared.TryReadBase64Payload(item, out string base64, out string mimeType)
            ? (true, base64, mimeType) : (false, string.Empty, string.Empty);

    static int ReadInt(JsonObject node, string propertyName, int fallback) =>
        node[propertyName] is JsonValue value && value.TryGetValue(out int parsed) ? parsed : fallback;

    static string? TryReadString(JsonObject node, string propertyName) => TryReadString(node[propertyName]);
    static string? TryReadString(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? parsed) ? parsed : null;

    sealed class ThinkTagStreamSanitizer
    {
        const string OpenTag = "<think>";
        const string CloseTag = "</think>";
        const int LeadingWhitespaceHoldLimit = 64;

        readonly StringBuilder _buffer = new();
        bool _insideThink;
        bool _seenOpenThink;
        bool _emittedVisibleContent;
        bool _trimLeadingWhitespace;

        public void AppendContent(string chunk, List<ProviderStreamEvent> output)
        {
            _buffer.Append(chunk);
            while (_buffer.Length > 0)
            {
                string current = _buffer.ToString();
                if (_insideThink)
                {
                    int closeIdx = current.IndexOf(CloseTag, StringComparison.OrdinalIgnoreCase);
                    if (closeIdx >= 0) { if (closeIdx > 0) output.Add(new ProviderStreamEvent(ProviderStreamEventKind.ThinkingDelta, Text: current[..closeIdx])); _buffer.Remove(0, closeIdx + CloseTag.Length); _insideThink = false; _trimLeadingWhitespace = true; continue; }
                    int emitLen = current.Length - CountTrailingTagPrefix(current, CloseTag);
                    if (emitLen > 0) { output.Add(new ProviderStreamEvent(ProviderStreamEventKind.ThinkingDelta, Text: current[..emitLen])); _buffer.Remove(0, emitLen); }
                    return;
                }
                if (_trimLeadingWhitespace)
                {
                    int ws = CountLeadingWhitespace(current);
                    if (ws > 0) { _buffer.Remove(0, ws); if (_buffer.Length == 0) return; current = _buffer.ToString(); }
                    _trimLeadingWhitespace = false;
                }
                int openIdx = current.IndexOf(OpenTag, StringComparison.OrdinalIgnoreCase);
                int orphanCloseIdx = !_seenOpenThink && !_emittedVisibleContent ? current.IndexOf(CloseTag, StringComparison.OrdinalIgnoreCase) : -1;
                if (orphanCloseIdx >= 0 && (openIdx < 0 || orphanCloseIdx < openIdx))
                {
                    string before = current[..orphanCloseIdx];
                    if (!string.IsNullOrWhiteSpace(before)) output.Add(new ProviderStreamEvent(ProviderStreamEventKind.ThinkingDelta, Text: before));
                    _buffer.Remove(0, orphanCloseIdx + CloseTag.Length);
                    _trimLeadingWhitespace = true;
                    continue;
                }
                if (openIdx >= 0) { if (openIdx > 0) EmitContent(current[..openIdx], output); _buffer.Remove(0, openIdx + OpenTag.Length); _insideThink = true; _seenOpenThink = true; continue; }
                if (!_seenOpenThink && !_emittedVisibleContent && current.Length <= LeadingWhitespaceHoldLimit && string.IsNullOrWhiteSpace(current)) return;

                int keepChars = CountTrailingTagPrefix(current, OpenTag);
                if (!_seenOpenThink && !_emittedVisibleContent) keepChars = Math.Max(keepChars, CountTrailingTagPrefix(current, CloseTag));
                int safeLen = current.Length - keepChars;
                if (safeLen > 0) { EmitContent(current[..safeLen], output); _buffer.Remove(0, safeLen); }
                return;
            }
        }

        public void Flush(List<ProviderStreamEvent> output)
        {
            if (_buffer.Length == 0) return;
            string remaining = _buffer.ToString();
            _buffer.Clear();
            if (_insideThink) { output.Add(new ProviderStreamEvent(ProviderStreamEventKind.ThinkingDelta, Text: remaining)); return; }
            if (_trimLeadingWhitespace) remaining = remaining.TrimStart();
            if (remaining.Length > 0) EmitContent(remaining, output);
        }

        void EmitContent(string text, List<ProviderStreamEvent> output)
        {
            if (!string.IsNullOrWhiteSpace(text)) _emittedVisibleContent = true;
            output.Add(new ProviderStreamEvent(ProviderStreamEventKind.ContentDelta, Text: text));
        }

        static int CountLeadingWhitespace(string text)
        {
            int idx = 0;
            while (idx < text.Length && char.IsWhiteSpace(text[idx])) idx++;
            return idx;
        }

        static int CountTrailingTagPrefix(string text, string tag)
        {
            int maxLen = Math.Min(text.Length, tag.Length - 1);
            for (int len = maxLen; len > 0; len--)
                if (text.AsSpan(text.Length - len, len).Equals(tag.AsSpan(0, len), StringComparison.OrdinalIgnoreCase))
                    return len;
            return 0;
        }
    }

    sealed class ActiveTurnHandle(CancellationTokenSource cts) : IDisposable
    {
        readonly Lock _gate = new();
        bool _disposed;
        public CancellationToken Token => cts.Token;
        public void TryCancel() { lock (_gate) { if (!_disposed) cts.Cancel(); } }
        public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; cts.Dispose(); } }
    }

    sealed class ToolCallAccumulator
    {
        public string CallId = string.Empty;
        public string Name = string.Empty;
        public readonly StringBuilder Arguments = new();
    }
}
