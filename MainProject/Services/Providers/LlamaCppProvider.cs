using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Streams OpenAI-compatible chat completions, reasoning traces, native tool calls, multimodal vision payloads,
/// and KV-cache reuse usage stats from a locally managed <c>llama-server.exe</c> instance.
/// </summary>
public sealed class LlamaCppProvider : ILlmProvider
{
    const bool IsLogEnabled = true;
    const string ProviderIdentifier = "LlamaCpp";
    const string ProviderDisplayName = "Local GGUF (llama.cpp Vulkan)";

    /// <summary>Shared singleton instance.</summary>
    public static readonly LlamaCppProvider Shared = new();

    static readonly HttpClient SharedHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTurnTokens = new(StringComparer.Ordinal);
    int _activeRequestCount;

    /// <inheritdoc />
    public LlmProviderKind Kind => LlmProviderKind.LlamaCpp;

    /// <inheritdoc />
    public string ProviderId => ProviderIdentifier;

    /// <inheritdoc />
    public string DisplayName => ProviderDisplayName;

    /// <summary>Compiles an OpenAI-compatible <c>/v1/chat/completions</c> JSON body with KV slot pinning (<c>id_slot: 0</c>, <c>cache_prompt: true</c>) and strict vision checks.</summary>
    /// <param name="request">Turn request inputs.</param>
    /// <param name="serverSupportsVision">Whether the active local server loaded a vision projector (<c>modalities.vision</c> / <c>mmproj</c>).</param>
    /// <param name="attachmentReader">Optional delegate supplying Base64 bytes and MIME type; defaults to <see cref="SessionAttachmentService.Shared"/>.</param>
    /// <param name="errorCode">Structured error code returned when compilation fails.</param>
    /// <param name="errorMessage">Diagnostic message describing why compilation failed.</param>
    /// <returns>Compiled request JSON object, or null when vision is unsupported or an attachment cannot be read.</returns>
    public static JsonObject? BuildChatCompletionPayload(
        ProviderTurnRequest request,
        bool serverSupportsVision,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)>? attachmentReader,
        out ProviderErrorCode errorCode,
        out string errorMessage)
    {
        ArgumentNullException.ThrowIfNull(request);
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment = attachmentReader ?? ReadAttachmentFromService;
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;

        JsonArray messages = [];
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt.Trim() });
        }

        foreach (ChatMessage message in request.Session.Messages)
        {
            if (!TryAppendMessage(messages, message, serverSupportsVision, readAttachment, out errorCode, out errorMessage))
            {
                return null;
            }
        }

        JsonObject payload = new()
        {
            ["model"] = Path.GetFileNameWithoutExtension(request.ActiveModelId),
            ["messages"] = messages,
            ["stream"] = true,
            ["stream_options"] = new JsonObject { ["include_usage"] = true },
            ["id_slot"] = 0,
            ["cache_prompt"] = true,
            ["temperature"] = request.Temperature
        };

        if (request.MaxOutputTokens > 0)
        {
            payload["max_tokens"] = request.MaxOutputTokens;
        }

        if (request.Tools.Count > 0)
        {
            payload["tools"] = BuildOpenAiTools(request.Tools);
        }

        if (request.ThinkingLevel != ThinkingLevel.Off)
        {
            payload["reasoning_effort"] = request.ThinkingLevel.ToString().ToLowerInvariant();
        }

        return payload;
    }

    /// <inheritdoc />
    public async Task<ProviderConnectionStatus> GetStatusAsync(CancellationToken ct = default)
    {
        bool isBusy = Volatile.Read(ref _activeRequestCount) > 0;
        bool healthy = await LlamaServerProcessManager.Shared.CheckHealthAsync(ct).ConfigureAwait(false);
        if (healthy)
        {
            LlamaServerCapabilities? caps = LlamaServerProcessManager.Shared.CurrentCapabilities;
            string visionLabel = caps?.SupportsVision == true ? "vision enabled" : "text-only";
            return new ProviderConnectionStatus(
                Kind,
                IsAvailable: true,
                IsBusy: isBusy,
                IsAuthenticated: true,
                Summary: "llama-server ready",
                Detail: $"{LlamaServerProcessManager.GetBaseUrl()} ({visionLabel})");
        }

        IReadOnlyList<ModelDescriptor> models = LlamaServerProcessManager.ScanLocalGgufModels();
        bool hasExecutable = !string.IsNullOrWhiteSpace(Settings.LlamaServerExecutablePath.Value) || LlamaServerProcessManager.TryDetectExecutableInPath() is not null;
        string detail = !hasExecutable
            ? "Configure llama-server.exe path in Settings."
            : models.Count == 0
                ? "Configure a GGUF models folder or file in Settings."
                : $"Server stopped; {models.Count} local GGUF model(s) ready to launch.";

        return new ProviderConnectionStatus(
            Kind,
            IsAvailable: hasExecutable && models.Count > 0,
            IsBusy: isBusy,
            IsAuthenticated: true,
            Summary: hasExecutable && models.Count > 0 ? "llama-server idle (auto-starts)" : "llama-server unavailable",
            Detail: detail,
            ErrorCode: hasExecutable && models.Count > 0 ? ProviderErrorCode.None : ProviderErrorCode.ServerNotRunning);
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
        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeTurnTokens[request.Session.Id] = linkedCts;
        Interlocked.Increment(ref _activeRequestCount);

        HttpResponseMessage? response = null;
        try
        {
            (bool ready, LlamaServerCapabilities? caps, string? startError) = await LlamaServerProcessManager.Shared
                .EnsureServerRunningAsync(request.ActiveModelId, linkedCts.Token)
                .ConfigureAwait(false);
            if (!ready)
            {
                yield return new ProviderStreamEvent(
                    ProviderStreamEventKind.Error,
                    ErrorCode: ProviderErrorCode.ServerNotRunning,
                    ErrorMessage: startError ?? "llama-server could not be started.");
                yield break;
            }

            bool supportsVision = caps?.SupportsVision == true;
            JsonObject? payload = BuildChatCompletionPayload(request, supportsVision, null, out ProviderErrorCode compileError, out string compileMessage);
            if (payload is null)
            {
                yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: compileError, ErrorMessage: compileMessage);
                yield break;
            }

            string url = $"{LlamaServerProcessManager.GetBaseUrl()}/v1/chat/completions";
            string bodyJson = payload.ToJsonString();
            ProviderStreamEvent? startupError = null;
            try
            {
                using HttpRequestMessage req = new(HttpMethod.Post, url);
                req.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
                response = await SharedHttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linkedCts.Token).WaitAsync(linkedCts.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    string errorBody = await response.Content.ReadAsStringAsync(linkedCts.Token).WaitAsync(linkedCts.Token).ConfigureAwait(false);
                    startupError = new ProviderStreamEvent(
                        ProviderStreamEventKind.Error,
                        ErrorCode: ProviderErrorCode.ProtocolError,
                        ErrorMessage: $"llama-server HTTP {(int)response.StatusCode}: {errorBody}");
                }
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
            {
                startupError = new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.Canceled, ErrorMessage: "Local generation canceled.");
            }
            catch (Exception ex)
            {
                startupError = new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.NetworkError, ErrorMessage: ex.Message);
            }

            if (startupError is not null || response is null)
            {
                yield return startupError ?? new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.NetworkError, ErrorMessage: "Empty response from llama-server.");
                yield break;
            }

            await foreach (ProviderStreamEvent ev in ReadSseEventsAsync(response, linkedCts.Token).ConfigureAwait(false))
            {
                yield return ev;
            }
        }
        finally
        {
            response?.Dispose();
            _activeTurnTokens.TryRemove(request.Session.Id, out _);
            Interlocked.Decrement(ref _activeRequestCount);
        }
    }

    /// <inheritdoc />
    public Task CancelActiveTurnAsync(string sessionId, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(sessionId) && _activeTurnTokens.TryGetValue(sessionId, out CancellationTokenSource? cts))
        {
            cts.Cancel();
        }

        return Task.CompletedTask;
    }

    static async IAsyncEnumerable<ProviderStreamEvent> ReadSseEventsAsync(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        using StreamReader reader = new(stream, Encoding.UTF8);

        Dictionary<int, ToolCallAccumulator> pendingCalls = [];
        int inputTokens = 0;
        int outputTokens = 0;
        int cacheHitTokens = 0;
        bool hasUsage = false;

        while (await reader.ReadLineAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            string data = line[5..].Trim();
            if (data.Length == 0 || string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (ProviderStreamEvent ev in ParseSseChunk(data, pendingCalls, ref inputTokens, ref outputTokens, ref cacheHitTokens, ref hasUsage))
            {
                yield return ev;
            }
        }

        foreach (ToolCallAccumulator acc in pendingCalls.OrderBy(static pair => pair.Key).Select(static pair => pair.Value))
        {
            if (string.IsNullOrWhiteSpace(acc.Name))
            {
                continue;
            }

            yield return new ProviderStreamEvent(
                ProviderStreamEventKind.ToolCallRequested,
                ToolCall: new ToolCallRecord
                {
                    CallId = string.IsNullOrWhiteSpace(acc.CallId) ? Guid.NewGuid().ToString("N") : acc.CallId,
                    ToolName = acc.Name,
                    ArgumentsJson = acc.Arguments.Length == 0 ? "{}" : acc.Arguments.ToString(),
                    Status = ToolExecutionStatus.PendingApproval
                });
        }

        if (hasUsage)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Usage, InputTokens: inputTokens, OutputTokens: outputTokens, CacheHitTokens: cacheHitTokens);
        }

        yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed);
    }

    static List<ProviderStreamEvent> ParseSseChunk(
        string json,
        Dictionary<int, ToolCallAccumulator> pendingCalls,
        ref int inputTokens,
        ref int outputTokens,
        ref int cacheHitTokens,
        ref bool hasUsage)
    {
        List<ProviderStreamEvent> events = [];
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            Log($"[LlamaCpp] Skipped malformed SSE chunk: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return events;
        }

        if (root?["usage"] is JsonObject usage)
        {
            inputTokens = ReadInt(usage, "prompt_tokens", inputTokens);
            outputTokens = ReadInt(usage, "completion_tokens", outputTokens);
            hasUsage = true;
        }

        if (root?["timings"] is JsonObject timings)
        {
            cacheHitTokens = ReadInt(timings, "cache_n", cacheHitTokens);
            hasUsage = true;
        }

        if (root?["choices"] is not JsonArray choices || choices.Count == 0 || choices[0]?["delta"] is not JsonObject delta)
        {
            return events;
        }

        if (delta["reasoning_content"]?.GetValue<string>() is { Length: > 0 } reasoning)
        {
            events.Add(new ProviderStreamEvent(ProviderStreamEventKind.ThinkingDelta, Text: reasoning));
        }

        if (delta["content"]?.GetValue<string>() is { Length: > 0 } text)
        {
            events.Add(new ProviderStreamEvent(ProviderStreamEventKind.ContentDelta, Text: text));
        }

        if (delta["tool_calls"] is JsonArray toolCalls)
        {
            foreach (JsonNode? callNode in toolCalls)
            {
                if (callNode is not JsonObject callObj)
                {
                    continue;
                }

                int index = ReadInt(callObj, "index", 0);
                if (!pendingCalls.TryGetValue(index, out ToolCallAccumulator? acc))
                {
                    acc = new ToolCallAccumulator();
                    pendingCalls[index] = acc;
                }

                if (callObj["id"]?.GetValue<string>() is { Length: > 0 } id) acc.CallId = id;
                if (callObj["function"]?["name"]?.GetValue<string>() is { Length: > 0 } name) acc.Name = name;
                if (callObj["function"]?["arguments"]?.GetValue<string>() is { Length: > 0 } argsPart) acc.Arguments.Append(argsPart);
            }
        }

        return events;
    }

    static bool TryAppendMessage(
        JsonArray messages,
        ChatMessage message,
        bool serverSupportsVision,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out ProviderErrorCode errorCode,
        out string errorMessage)
    {
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;

        switch (message.Role)
        {
            case ChatRole.System:
                messages.Add(new JsonObject { ["role"] = "system", ["content"] = message.Content });
                return true;

            case ChatRole.Assistant:
                JsonObject assistant = new() { ["role"] = "assistant", ["content"] = message.Content };
                if (message.ToolCalls.Count > 0)
                {
                    JsonArray toolCalls = [];
                    foreach (ToolCallRecord call in message.ToolCalls)
                    {
                        toolCalls.Add(new JsonObject
                        {
                            ["id"] = call.CallId,
                            ["type"] = "function",
                            ["function"] = new JsonObject { ["name"] = call.ToolName, ["arguments"] = call.ArgumentsJson }
                        });
                    }

                    assistant["tool_calls"] = toolCalls;
                }

                messages.Add(assistant);
                return true;

            case ChatRole.Tool:
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = message.ToolCalls.FirstOrDefault()?.CallId ?? "call_0",
                    ["content"] = message.Content
                });
                return message.Attachments.Count == 0 || TryAppendMultimodalUserMessage(messages, "Attached tool image:", message.Attachments, serverSupportsVision, readAttachment, out errorCode, out errorMessage);

            case ChatRole.User:
                if (message.Attachments.Count == 0)
                {
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = message.Content });
                    return true;
                }

                return TryAppendMultimodalUserMessage(messages, message.Content, message.Attachments, serverSupportsVision, readAttachment, out errorCode, out errorMessage);

            default:
                return true;
        }
    }

    static bool TryAppendMultimodalUserMessage(
        JsonArray messages,
        string text,
        IReadOnlyList<AttachmentItem> attachments,
        bool serverSupportsVision,
        Func<AttachmentItem, (bool Ok, string Base64, string MimeType)> readAttachment,
        out ProviderErrorCode errorCode,
        out string errorMessage)
    {
        errorCode = ProviderErrorCode.None;
        errorMessage = string.Empty;

        bool hasVisualImages = attachments.Any(static item => item.IsVisualImage);
        if (hasVisualImages && !serverSupportsVision)
        {
            errorCode = ProviderErrorCode.VisionNotSupported;
            errorMessage = "Active local GGUF model has no vision/mmproj support for image attachments. Configure an mmproj file or select a vision-capable model.";
            return false;
        }

        JsonArray contentArray = [];
        if (!string.IsNullOrEmpty(text))
        {
            contentArray.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        }

        foreach (AttachmentItem item in attachments)
        {
            if (!item.IsVisualImage)
            {
                contentArray.Add(new JsonObject { ["type"] = "text", ["text"] = $"[Attached file: {item.FileName} ({item.MimeType})]" });
                continue;
            }

            (bool ok, string base64, string mimeType) = readAttachment(item);
            if (!ok || string.IsNullOrWhiteSpace(base64))
            {
                errorCode = ProviderErrorCode.AttachmentUploadFailed;
                errorMessage = $"Failed to read image attachment '{item.FileName}' for llama.cpp vision request.";
                return false;
            }

            string resolvedMime = string.IsNullOrWhiteSpace(mimeType) ? item.MimeType : mimeType;
            contentArray.Add(new JsonObject
            {
                ["type"] = "image_url",
                ["image_url"] = new JsonObject { ["url"] = $"data:{resolvedMime};base64,{base64}" }
            });
        }

        messages.Add(new JsonObject { ["role"] = "user", ["content"] = contentArray });
        return true;
    }

    static JsonArray BuildOpenAiTools(IReadOnlyList<ToolDefinition> tools)
    {
        JsonArray result = [];
        foreach (ToolDefinition tool in tools)
        {
            JsonObject properties = [];
            JsonArray required = [];
            foreach (ToolParameterSchema param in tool.Parameters)
            {
                JsonObject prop = new()
                {
                    ["type"] = GeminiPayloadCompiler.NormalizeSchemaType(param.JsonType),
                    ["description"] = param.Description
                };
                if (string.Equals(param.JsonType, "array", StringComparison.OrdinalIgnoreCase))
                {
                    prop["items"] = new JsonObject { ["type"] = GeminiPayloadCompiler.NormalizeSchemaType(param.ArrayItemType ?? "string") };
                }

                if (param.EnumValues is { Count: > 0 })
                {
                    JsonArray values = [];
                    foreach (string value in param.EnumValues) values.Add(value);
                    prop["enum"] = values;
                }

                properties[param.Name] = prop;
                if (param.IsRequired) required.Add(param.Name);
            }

            JsonObject schema = new() { ["type"] = "object", ["properties"] = properties };
            if (required.Count > 0) schema["required"] = required;

            result.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["parameters"] = schema
                }
            });
        }

        return result;
    }

    static (bool Ok, string Base64, string MimeType) ReadAttachmentFromService(AttachmentItem item) =>
        SessionAttachmentService.Shared.TryReadBase64Payload(item, out string base64, out string mimeType)
            ? (true, base64, mimeType)
            : (false, string.Empty, string.Empty);

    static int ReadInt(JsonObject node, string propertyName, int fallback) =>
        node[propertyName] is JsonValue value && value.TryGetValue(out int parsed) ? parsed : fallback;

    sealed class ToolCallAccumulator
    {
        public string CallId = string.Empty;
        public string Name = string.Empty;
        public readonly StringBuilder Arguments = new();
    }
}
