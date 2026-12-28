using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyCoolHarness.MainProject.DataModels;
using Polly.Timeout;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Streams multimodal responses, reasoning traces, and native function calls from the official Google Gemini
/// <c>v1beta</c> SSE API using a DPAPI-protected API key and Polly resilience policies.
/// </summary>
public sealed class GeminiApiProvider : ILlmProvider
{
    const bool IsLogEnabled = true;
    const string ProviderIdentifier = "GeminiApi";
    const string ProviderDisplayName = "Google Gemini API";
    const string DefaultBaseUrl = "https://generativelanguage.googleapis.com/v1beta";
    const string ApiKeyHeaderName = "x-goog-api-key";
    const string ModelsPrefix = "models/";
    const int DefaultContextWindowTokens = 1_048_576;
    const int DefaultMaxOutputTokens = 65_536;
    const int StatusCheckRetryCount = 1;
    const int ModelsRequestRetryCount = 2;
    const int StreamStartRetryCount = 2;
    const int MaxModelPages = 5;

    /// <summary>Shared singleton instance.</summary>
    public static readonly GeminiApiProvider Shared = new();

    static readonly HttpClient SharedHttpClient = CreateHttpClient();
    static readonly TimeSpan BodyReadTimeout = TimeSpan.FromSeconds(15);
    readonly ConcurrentDictionary<string, ActiveTurnHandle> _activeTurnTokens = new(StringComparer.Ordinal);
    int _activeRequestCount;

    /// <inheritdoc />
    public LlmProviderKind Kind => LlmProviderKind.GeminiApi;

    /// <inheritdoc />
    public string ProviderId => ProviderIdentifier;

    /// <inheritdoc />
    public string DisplayName => ProviderDisplayName;

    /// <inheritdoc />
    public async Task<ProviderConnectionStatus> GetStatusAsync(CancellationToken ct = default)
    {
        bool isBusy = Volatile.Read(ref _activeRequestCount) > 0;
        string apiKey = ReadApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new ProviderConnectionStatus(
                Kind,
                IsAvailable: false,
                IsBusy: isBusy,
                IsAuthenticated: false,
                Summary: "Gemini API key missing",
                Detail: "Configure a Gemini API key in Settings (stored with Windows DPAPI).",
                ErrorCode: ProviderErrorCode.MissingApiKey);
        }

        string url = $"{ResolveBaseUrl()}/models?pageSize=1";
        try
        {
            using HttpResponseMessage response = await SendResilientAsync(
                () => CreateRequest(HttpMethod.Get, url, apiKey),
                apiKey,
                StatusCheckRetryCount,
                TimeSpan.FromSeconds(10),
                TimeSpan.FromSeconds(25),
                ct,
                nameof(GetStatusAsync)).ConfigureAwait(false);

            return new ProviderConnectionStatus(
                Kind,
                IsAvailable: true,
                IsBusy: Volatile.Read(ref _activeRequestCount) > 0,
                IsAuthenticated: true,
                Summary: "Gemini API ready",
                Detail: $"Endpoint reachable: {ResolveBaseUrl()}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            ProviderErrorCode code = ClassifyException(ex);
            Log($"[GeminiApi] Status check failed ({code}): {RedactSecret(ex.Message, apiKey)}", LogLevel.Warning, isRun: IsLogEnabled);
            return new ProviderConnectionStatus(Kind, false, Volatile.Read(ref _activeRequestCount) > 0, false, $"Gemini API error: {code}", RedactSecret(ex.Message, apiKey), code);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(CancellationToken ct = default)
    {
        string apiKey = ReadApiKey();
        if (string.IsNullOrWhiteSpace(apiKey)) return GeminiPayloadCompiler.DefaultModels;

        string baseUrl = ResolveBaseUrl();
        List<ModelDescriptor> discovered = [];
        string? pageToken = null;
        bool fetchFailed = false;

        try
        {
            for (int page = 0; page < MaxModelPages; page++)
            {
                string url = string.IsNullOrWhiteSpace(pageToken)
                    ? $"{baseUrl}/models?pageSize=100"
                    : $"{baseUrl}/models?pageSize=100&pageToken={Uri.EscapeDataString(pageToken)}";

                using HttpResponseMessage response = await SendResilientAsync(
                    () => CreateRequest(HttpMethod.Get, url, apiKey),
                    apiKey,
                    ModelsRequestRetryCount,
                    TimeSpan.FromSeconds(15),
                    TimeSpan.FromSeconds(45),
                    ct,
                    nameof(ListModelsAsync)).ConfigureAwait(false);

                string json = await response.Content.ReadAsStringAsync(ct).WaitAsync(BodyReadTimeout, ct).ConfigureAwait(false);
                pageToken = ParseModelsPage(json, discovered);
                if (string.IsNullOrWhiteSpace(pageToken)) break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            fetchFailed = true;
            Log($"[GeminiApi] Model list fetch fell back to defaults: {RedactSecret(ex.Message, apiKey)}", LogLevel.Warning, isRun: IsLogEnabled);
        }

        return !fetchFailed && discovered.Count > 0 ? discovered : GeminiPayloadCompiler.DefaultModels;
    }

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
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: "Gemini API turn session ID is missing.");
            yield break;
        }

        if (string.IsNullOrWhiteSpace(request.ActiveModelId))
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: "Gemini API model ID is missing.");
            yield break;
        }

        string apiKey = ReadApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.MissingApiKey, ErrorMessage: "Gemini API key is not configured. Add it in Settings.");
            yield break;
        }

        if (!GeminiPayloadCompiler.TryBuildGenerateContentPayload(request, null, out JsonObject? payload, out ProviderErrorCode compileError, out string compileMessage) || payload is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: compileError, ErrorMessage: compileMessage);
            yield break;
        }

        using ActiveTurnHandle turnHandle = new(CancellationTokenSource.CreateLinkedTokenSource(ct));
        _activeTurnTokens[request.Session.Id] = turnHandle;
        Interlocked.Increment(ref _activeRequestCount);

        HttpResponseMessage? response = null;
        ProviderStreamEvent? startupError = null;
        string trimmedModel = request.ActiveModelId.Trim();
        string modelId = trimmedModel.StartsWith(ModelsPrefix, StringComparison.OrdinalIgnoreCase) ? trimmedModel[ModelsPrefix.Length..] : trimmedModel;
        string url = $"{ResolveBaseUrl()}/models/{Uri.EscapeDataString(modelId)}:streamGenerateContent?alt=sse";
        string bodyJson = payload.ToJsonString();

        try
        {
            try
            {
                response = await SendResilientAsync(
                    () =>
                    {
                        HttpRequestMessage req = CreateRequest(HttpMethod.Post, url, apiKey);
                        req.Content = new StringContent(bodyJson, Encoding.UTF8, "application/json");
                        return req;
                    },
                    apiKey,
                    StreamStartRetryCount,
                    TimeSpan.FromSeconds(45),
                    TimeSpan.FromSeconds(150),
                    turnHandle.Token,
                    nameof(StreamTurnAsync)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (turnHandle.Token.IsCancellationRequested)
            {
                startupError = new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.Canceled, ErrorMessage: "Gemini API turn canceled.");
            }
            catch (Exception ex)
            {
                startupError = new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ClassifyException(ex), ErrorMessage: RedactSecret(ex.Message, apiKey));
            }

            if (startupError is not null || response is null)
            {
                yield return startupError ?? new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.NetworkError, ErrorMessage: "Empty HTTP response.");
                yield break;
            }

            await foreach (ProviderStreamEvent ev in ReadSseStreamAsync(response, turnHandle.Token).ConfigureAwait(false))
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

    static async IAsyncEnumerable<ProviderStreamEvent> ReadSseStreamAsync(
        HttpResponseMessage response,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        using StreamReader reader = new(stream, Encoding.UTF8);

        int inputTokens = 0;
        int outputTokens = 0;
        int cacheHitTokens = 0;
        bool emittedUsage = false;

        while (await reader.ReadLineAsync(ct).AsTask().WaitAsync(ct).ConfigureAwait(false) is { } line)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
            string data = line[5..].Trim();
            if (data.Length == 0 || string.Equals(data, "[DONE]", StringComparison.Ordinal)) continue;

            foreach (ProviderStreamEvent ev in ParseSsePayload(data, ref inputTokens, ref outputTokens, ref cacheHitTokens, ref emittedUsage))
            {
                yield return ev;
                if (ev.Kind == ProviderStreamEventKind.Error) yield break;
            }
        }

        if (emittedUsage)
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Usage, InputTokens: inputTokens, OutputTokens: outputTokens, CacheHitTokens: cacheHitTokens);

        yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed);
    }

    static List<ProviderStreamEvent> ParseSsePayload(
        string json,
        ref int inputTokens,
        ref int outputTokens,
        ref int cacheHitTokens,
        ref bool emittedUsage)
    {
        List<ProviderStreamEvent> events = [];
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException ex)
        {
            Log($"[GeminiApi] Skipped malformed SSE chunk: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return events;
        }

        if (TryCreateErrorEvent(root?["error"]) is { } apiError)
        {
            events.Add(apiError);
            return events;
        }

        if (root?["promptFeedback"] is JsonObject feedback && TryReadString(feedback, "blockReason") is { Length: > 0 } blockReason)
        {
            events.Add(new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: $"Gemini prompt blocked: {blockReason}."));
            return events;
        }

        if (root?["usageMetadata"] is JsonObject usage)
        {
            inputTokens = ReadInt(usage, "promptTokenCount", inputTokens);
            outputTokens = ReadInt(usage, "candidatesTokenCount", outputTokens);
            cacheHitTokens = ReadInt(usage, "cachedContentTokenCount", cacheHitTokens);
            emittedUsage = true;
        }

        if (root?["candidates"] is not JsonArray candidates || candidates.Count == 0 || candidates[0] is not JsonObject candidate)
            return events;

        if (candidate["content"]?["parts"] is JsonArray parts)
        {
            foreach (JsonNode? partNode in parts)
            {
                if (partNode is not JsonObject part) continue;
                bool isThought = TryReadBool(part, "thought");
                if (TryReadString(part, "text") is { Length: > 0 } text)
                    events.Add(new ProviderStreamEvent(isThought ? ProviderStreamEventKind.ThinkingDelta : ProviderStreamEventKind.ContentDelta, Text: text));

                if (part["functionCall"] is JsonObject fn)
                {
                    string? name = TryReadString(fn, "name");
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        events.Add(new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: "Gemini returned a functionCall without a name."));
                        return events;
                    }

                    events.Add(new ProviderStreamEvent(
                        ProviderStreamEventKind.ToolCallRequested,
                        ToolCall: new ToolCallRecord
                        {
                            CallId = Guid.NewGuid().ToString("N"),
                            ToolName = name.Trim(),
                            ArgumentsJson = fn["args"]?.ToJsonString() ?? "{}",
                            ThoughtSignature = TryReadString(part, "thoughtSignature"),
                            Status = ToolExecutionStatus.PendingApproval
                        }));
                }
            }
        }

        string? finishReason = TryReadString(candidate, "finishReason");
        if (IsErrorFinishReason(finishReason))
        {
            string? finishMessage = TryReadString(candidate, "finishMessage");
            string message = string.IsNullOrWhiteSpace(finishMessage)
                ? $"Gemini generation stopped with finishReason '{finishReason}'."
                : $"Gemini generation stopped with finishReason '{finishReason}': {finishMessage}";
            events.Add(new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: message));
        }

        return events;
    }

    static ProviderStreamEvent? TryCreateErrorEvent(JsonNode? errorNode)
    {
        if (errorNode is null) return null;
        if (errorNode is not JsonObject errorObj)
            return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.ProtocolError, ErrorMessage: TryReadString(errorNode) ?? errorNode.ToJsonString());

        int httpCode = ReadInt(errorObj, "code", 0);
        string status = TryReadString(errorObj, "status") ?? string.Empty;
        string message = TryReadString(errorObj, "message") ?? errorObj.ToJsonString();
        ProviderErrorCode errorCode = httpCode == 429 || string.Equals(status, "RESOURCE_EXHAUSTED", StringComparison.OrdinalIgnoreCase)
            ? ProviderErrorCode.RateLimited
            : httpCode is 401 or 403 || string.Equals(status, "UNAUTHENTICATED", StringComparison.OrdinalIgnoreCase) || string.Equals(status, "PERMISSION_DENIED", StringComparison.OrdinalIgnoreCase)
                ? ProviderErrorCode.NotAuthenticated
                : ProviderErrorCode.ProtocolError;
        return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: errorCode, ErrorMessage: message);
    }

    static string? ParseModelsPage(string json, List<ModelDescriptor> discovered)
    {
        JsonNode? root = JsonNode.Parse(json);
        if (root?["models"] is JsonArray models)
        {
            foreach (JsonNode? node in models)
            {
                if (node is not JsonObject item) continue;
                string rawName = TryReadString(item, "name") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawName)) continue;

                string id = rawName.StartsWith(ModelsPrefix, StringComparison.OrdinalIgnoreCase) ? rawName[ModelsPrefix.Length..] : rawName;
                bool supportsGenerate = item["supportedGenerationMethods"] is JsonArray methods &&
                    methods.Any(static method => string.Equals(TryReadString(method), "generateContent", StringComparison.Ordinal));
                if (!supportsGenerate) continue;

                string displayName = TryReadString(item, "displayName") ?? id;
                discovered.Add(new ModelDescriptor(id, displayName, LlmProviderKind.GeminiApi,
                    ReadInt(item, "inputTokenLimit", DefaultContextWindowTokens),
                    ReadInt(item, "outputTokenLimit", DefaultMaxOutputTokens),
                    SupportsThinking: true, SupportsNativeTools: true));
            }
        }

        return root is JsonObject rootObj ? TryReadString(rootObj, "nextPageToken") : null;
    }

    static async Task<HttpResponseMessage> SendResilientAsync(
        Func<HttpRequestMessage> requestFactory,
        string apiKey,
        int retryCount,
        TimeSpan attemptTimeout,
        TimeSpan totalTimeout,
        CancellationToken ct,
        string operationName) =>
        await Resilience.ExecuteResilientlyAsync(
            async attemptToken =>
            {
                using HttpRequestMessage request = requestFactory();
                HttpResponseMessage response = await SharedHttpClient
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attemptToken)
                    .WaitAsync(attemptToken)
                    .ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return response;

                HttpStatusCode statusCode = response.StatusCode;
                string body = await response.Content.ReadAsStringAsync(attemptToken).WaitAsync(attemptToken).ConfigureAwait(false);
                response.Dispose();
                throw new HttpRequestException($"Gemini API HTTP {(int)statusCode}: {RedactSecret(body, apiKey)}", null, statusCode);
            },
            shouldRetry: static ex => ex is HttpRequestException http &&
                (http.StatusCode is null or HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout),
            cancellationToken: ct,
            retryCount: retryCount,
            attemptTimeout: attemptTimeout,
            totalTimeout: totalTimeout,
            operationName: operationName).ConfigureAwait(false);

    static bool IsErrorFinishReason(string? finishReason) =>
        !string.IsNullOrWhiteSpace(finishReason) &&
        !string.Equals(finishReason, "STOP", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(finishReason, "MAX_TOKENS", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(finishReason, "FINISH_REASON_UNSPECIFIED", StringComparison.OrdinalIgnoreCase);

    static HttpRequestMessage CreateRequest(HttpMethod method, string url, string apiKey)
    {
        HttpRequestMessage request = new(method, url);
        request.Headers.Add(ApiKeyHeaderName, apiKey);
        return request;
    }

    static string ReadApiKey() => SessionCryptoService.Shared.UnprotectDpapiString(Settings.GeminiApiKeyEncrypted.Value);
    static string ResolveBaseUrl()
    {
        string configured = Settings.GeminiApiBaseUrl.Value;
        return string.IsNullOrWhiteSpace(configured) ? DefaultBaseUrl : configured.Trim().TrimEnd('/');
    }

    static ProviderErrorCode ClassifyException(Exception ex) => ex switch
    {
        OperationCanceledException => ProviderErrorCode.Canceled,
        TimeoutRejectedException or TimeoutException => ProviderErrorCode.Timeout,
        HttpRequestException http when http.StatusCode == HttpStatusCode.TooManyRequests => ProviderErrorCode.RateLimited,
        HttpRequestException http when http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ProviderErrorCode.NotAuthenticated,
        HttpRequestException => ProviderErrorCode.NetworkError,
        _ => ProviderErrorCode.Unknown
    };

    static string RedactSecret(string text, string secret) =>
        string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(text) ? text : text.Replace(secret, "***REDACTED***", StringComparison.Ordinal);

    static int ReadInt(JsonObject node, string propertyName, int fallback) =>
        node[propertyName] is JsonValue value && value.TryGetValue(out int parsed) ? parsed : fallback;

    static string? TryReadString(JsonObject node, string propertyName) => TryReadString(node[propertyName]);
    static string? TryReadString(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? parsed) ? parsed : null;
    static bool TryReadBool(JsonObject node, string propertyName) => node[propertyName] is JsonValue value && value.TryGetValue(out bool parsed) && parsed;
    static HttpClient CreateHttpClient() => new() { Timeout = Timeout.InfiniteTimeSpan };

    sealed class ActiveTurnHandle(CancellationTokenSource cts) : IDisposable
    {
        readonly Lock _gate = new();
        bool _disposed;

        /// <summary>Gets the linked cancellation token for this turn.</summary>
        public CancellationToken Token => cts.Token;

        /// <summary>Signals cancellation when the handle has not yet been disposed.</summary>
        public void TryCancel()
        {
            lock (_gate)
            {
                if (!_disposed) cts.Cancel();
            }
        }

        /// <summary>Marks the handle disposed and releases the underlying cancellation token source.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                cts.Dispose();
            }
        }
    }
}
