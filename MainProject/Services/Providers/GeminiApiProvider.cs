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
    readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTurnTokens = new(StringComparer.Ordinal);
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
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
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
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return GeminiPayloadCompiler.DefaultModels;
        }

        string baseUrl = ResolveBaseUrl();
        List<ModelDescriptor> discovered = [];
        string? pageToken = null;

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

                string json = await response.Content.ReadAsStringAsync(ct).WaitAsync(ct).ConfigureAwait(false);
                pageToken = ParseModelsPage(json, discovered);
                if (string.IsNullOrWhiteSpace(pageToken))
                {
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            Log($"[GeminiApi] Model list fetch fell back to defaults: {RedactSecret(ex.Message, apiKey)}", LogLevel.Warning, isRun: IsLogEnabled);
        }

        return discovered.Count > 0 ? discovered : GeminiPayloadCompiler.DefaultModels;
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
        string apiKey = ReadApiKey();
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            yield return new ProviderStreamEvent(
                ProviderStreamEventKind.Error,
                ErrorCode: ProviderErrorCode.MissingApiKey,
                ErrorMessage: "Gemini API key is not configured. Add it in Settings.");
            yield break;
        }

        if (!GeminiPayloadCompiler.TryBuildGenerateContentPayload(request, null, out JsonObject? payload, out ProviderErrorCode compileError, out string compileMessage) || payload is null)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: compileError, ErrorMessage: compileMessage);
            yield break;
        }

        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeTurnTokens[request.Session.Id] = linkedCts;
        Interlocked.Increment(ref _activeRequestCount);

        HttpResponseMessage? response = null;
        ProviderStreamEvent? startupError = null;
        string modelId = request.ActiveModelId.StartsWith(ModelsPrefix, StringComparison.OrdinalIgnoreCase)
            ? request.ActiveModelId[ModelsPrefix.Length..]
            : request.ActiveModelId;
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
                    linkedCts.Token,
                    nameof(StreamTurnAsync)).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (linkedCts.IsCancellationRequested)
            {
                startupError = new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.Canceled, ErrorMessage: "Gemini API turn canceled.");
            }
            catch (Exception ex)
            {
                ProviderErrorCode code = ClassifyException(ex);
                startupError = new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: code, ErrorMessage: RedactSecret(ex.Message, apiKey));
            }

            if (startupError is not null || response is null)
            {
                yield return startupError ?? new ProviderStreamEvent(ProviderStreamEventKind.Error, ErrorCode: ProviderErrorCode.NetworkError, ErrorMessage: "Empty HTTP response.");
                yield break;
            }

            await foreach (ProviderStreamEvent ev in ReadSseStreamAsync(response, linkedCts.Token).ConfigureAwait(false))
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
            if (!line.StartsWith("data:", StringComparison.Ordinal))
            {
                continue;
            }

            string data = line[5..].Trim();
            if (data.Length == 0 || string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                continue;
            }

            foreach (ProviderStreamEvent ev in ParseSsePayload(data, ref inputTokens, ref outputTokens, ref cacheHitTokens, ref emittedUsage))
            {
                yield return ev;
            }
        }

        if (emittedUsage)
        {
            yield return new ProviderStreamEvent(ProviderStreamEventKind.Usage, InputTokens: inputTokens, OutputTokens: outputTokens, CacheHitTokens: cacheHitTokens);
        }

        yield return new ProviderStreamEvent(ProviderStreamEventKind.Completed);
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

    static List<ProviderStreamEvent> ParseSsePayload(
        string json,
        ref int inputTokens,
        ref int outputTokens,
        ref int cacheHitTokens,
        ref bool emittedUsage)
    {
        List<ProviderStreamEvent> events = [];
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            Log($"[GeminiApi] Skipped malformed SSE chunk: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return events;
        }

        if (root?["usageMetadata"] is JsonObject usage)
        {
            inputTokens = ReadInt(usage, "promptTokenCount", inputTokens);
            outputTokens = ReadInt(usage, "candidatesTokenCount", outputTokens);
            cacheHitTokens = ReadInt(usage, "cachedContentTokenCount", cacheHitTokens);
            emittedUsage = true;
        }

        if (root?["candidates"] is not JsonArray candidates || candidates.Count == 0)
        {
            return events;
        }

        if (candidates[0]?["content"]?["parts"] is not JsonArray parts)
        {
            return events;
        }

        foreach (JsonNode? partNode in parts)
        {
            if (partNode is not JsonObject part)
            {
                continue;
            }

            bool isThought = part["thought"]?.GetValue<bool>() == true;
            if (part["text"]?.GetValue<string>() is { Length: > 0 } text)
            {
                events.Add(new ProviderStreamEvent(isThought ? ProviderStreamEventKind.ThinkingDelta : ProviderStreamEventKind.ContentDelta, Text: text));
            }

            if (part["functionCall"] is JsonObject fn)
            {
                string name = fn["name"]?.GetValue<string>() ?? string.Empty;
                string argsJson = fn["args"]?.ToJsonString() ?? "{}";
                string? signature = part["thoughtSignature"]?.GetValue<string>();
                events.Add(new ProviderStreamEvent(
                    ProviderStreamEventKind.ToolCallRequested,
                    ToolCall: new ToolCallRecord
                    {
                        CallId = Guid.NewGuid().ToString("N"),
                        ToolName = name,
                        ArgumentsJson = argsJson,
                        ThoughtSignature = signature,
                        Status = ToolExecutionStatus.PendingApproval
                    }));
            }
        }

        return events;
    }

    static string? ParseModelsPage(string json, List<ModelDescriptor> discovered)
    {
        JsonNode? root = JsonNode.Parse(json);
        if (root?["models"] is JsonArray models)
        {
            foreach (JsonNode? node in models)
            {
                if (node is not JsonObject item)
                {
                    continue;
                }

                string rawName = item["name"]?.GetValue<string>() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    continue;
                }

                string id = rawName.StartsWith(ModelsPrefix, StringComparison.OrdinalIgnoreCase) ? rawName[ModelsPrefix.Length..] : rawName;
                bool supportsGenerate = item["supportedGenerationMethods"] is JsonArray methods &&
                    methods.Any(static method => string.Equals(method?.GetValue<string>(), "generateContent", StringComparison.Ordinal));
                if (!supportsGenerate)
                {
                    continue;
                }

                string displayName = item["displayName"]?.GetValue<string>() ?? id;
                int inputLimit = ReadInt(item, "inputTokenLimit", DefaultContextWindowTokens);
                int outputLimit = ReadInt(item, "outputTokenLimit", DefaultMaxOutputTokens);
                discovered.Add(new ModelDescriptor(id, displayName, LlmProviderKind.GeminiApi, inputLimit, outputLimit, SupportsThinking: true, SupportsNativeTools: true));
            }
        }

        return root?["nextPageToken"]?.GetValue<string>();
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
                if (response.IsSuccessStatusCode)
                {
                    return response;
                }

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

    static HttpRequestMessage CreateRequest(HttpMethod method, string url, string apiKey)
    {
        HttpRequestMessage request = new(method, url);
        request.Headers.Add(ApiKeyHeaderName, apiKey);
        return request;
    }

    static string ReadApiKey() =>
        SessionCryptoService.Shared.UnprotectDpapiString(Settings.GeminiApiKeyEncrypted.Value);

    static string ResolveBaseUrl()
    {
        string configured = Settings.GeminiApiBaseUrl.Value;
        return string.IsNullOrWhiteSpace(configured) ? DefaultBaseUrl : configured.Trim().TrimEnd('/');
    }

    static ProviderErrorCode ClassifyException(Exception ex) =>
        ex switch
        {
            OperationCanceledException => ProviderErrorCode.Canceled,
            TimeoutRejectedException or TimeoutException => ProviderErrorCode.Timeout,
            HttpRequestException http when http.StatusCode == HttpStatusCode.TooManyRequests => ProviderErrorCode.RateLimited,
            HttpRequestException http when http.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => ProviderErrorCode.NotAuthenticated,
            HttpRequestException => ProviderErrorCode.NetworkError,
            _ => ProviderErrorCode.Unknown
        };

    static string RedactSecret(string text, string secret) =>
        string.IsNullOrEmpty(secret) || string.IsNullOrEmpty(text)
            ? text
            : text.Replace(secret, "***REDACTED***", StringComparison.Ordinal);

    static int ReadInt(JsonObject node, string propertyName, int fallback) =>
        node[propertyName] is JsonValue value && value.TryGetValue(out int parsed) ? parsed : fallback;

    static HttpClient CreateHttpClient() =>
        new() { Timeout = Timeout.InfiniteTimeSpan };
}
