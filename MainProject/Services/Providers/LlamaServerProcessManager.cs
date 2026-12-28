using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Platform;
using Polly.Timeout;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>Describes runtime slot, context, chat format, tool, and vision capabilities reported by a running <c>llama-server.exe</c> instance.</summary>
/// <param name="TotalSlots">Parallel KV cache slots exposed by <c>/props</c>.</param>
/// <param name="ContextSize">Effective context window size in tokens.</param>
/// <param name="ModelAlias">Model alias reported by the server or derived from the GGUF filename.</param>
/// <param name="ChatFormat">Active chat template format reported by <c>/slots</c>.</param>
/// <param name="SupportsTools">True when the loaded template supports native tool calls.</param>
/// <param name="SupportsParallelToolCalls">True when parallel tool calls are supported.</param>
/// <param name="SupportsReasoningEffort">True when <c>reasoning_effort</c> is accepted.</param>
/// <param name="SupportsVision">True when <c>/props</c> reports <c>modalities.vision</c> or an <c>mmproj</c> file was attached.</param>
public sealed record LlamaServerCapabilities(
    int TotalSlots,
    int ContextSize,
    string ModelAlias,
    string ChatFormat,
    bool SupportsTools,
    bool SupportsParallelToolCalls,
    bool SupportsReasoningEffort,
    bool SupportsVision);

/// <summary>
/// Manages the local loopback Vulkan <c>llama-server.exe</c> child process, discovers GGUF and matching
/// <c>*mmproj*.gguf</c> files, probes <c>/health</c>/<c>/props</c>/<c>/slots</c>, and saves/restores KV slot state.
/// </summary>
public sealed class LlamaServerProcessManager
{
    const bool IsLogEnabled = true;
    const string LoopbackHost = "127.0.0.1";
    const string ExecutableFileName = "llama-server.exe";
    const string MmprojMarker = "mmproj";
    const int DefaultPort = 11435;
    const int MinimumValidPort = 1024;
    const int MaximumValidPort = 65535;
    const int DefaultContextSize = 16384;
    const int DefaultMaxOutputTokens = 8192;
    const int MaximumBufferedLogLines = 80;
    const int HealthPollIntervalMs = 250;
    const int StartupTimeoutSeconds = 180;
    const int HealthCheckTimeoutSeconds = 5;
    const int HealthPollRetryCount = 10;
    const int GracefulExitWaitMs = 2000;

    /// <summary>Shared singleton instance.</summary>
    public static readonly LlamaServerProcessManager Shared = new();

    static readonly HttpClient SharedHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(HealthCheckTimeoutSeconds);
    readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    readonly Lock _outputLock = new();
    readonly Queue<string> _recentOutputLines = new();
    Process? _runningProcess;
    string? _activeLaunchSignature;

    /// <summary>Gets capabilities discovered from the most recently started or probed server instance.</summary>
    public LlamaServerCapabilities? CurrentCapabilities { get; private set; }

    /// <summary>Gets the operating system process identifier of the running <c>llama-server.exe</c> process, or null when stopped.</summary>
    public int? ActiveProcessId
    {
        get
        {
            Process? process = Volatile.Read(ref _runningProcess);
            if (process is null) return null;
            try { return process.HasExited ? null : process.Id; }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException) { return null; }
        }
    }

    /// <summary>Gets whether the managed <c>llama-server.exe</c> process is currently alive.</summary>
    public bool IsProcessRunning => ActiveProcessId.HasValue;

    /// <summary>Returns the validated localhost port configured in <see cref="Settings.LlamaServerPort"/>.</summary>
    /// <returns>TCP port number clamped into the non-privileged user range.</returns>
    public static int ResolvePort()
    {
        int port = Settings.LlamaServerPort.Value;
        return port >= MinimumValidPort && port <= MaximumValidPort ? port : DefaultPort;
    }

    /// <summary>Returns the loopback base URL for the configured <c>llama-server</c> port.</summary>
    /// <returns>HTTP base URL without trailing slash.</returns>
    public static string GetBaseUrl() => $"http://{LoopbackHost}:{ResolvePort()}";

    /// <summary>Searches fully qualified <c>PATH</c> directories for <c>llama-server.exe</c>.</summary>
    /// <returns>Full path to the executable when found; otherwise null.</returns>
    public static string? TryDetectExecutableInPath()
    {
        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar)) return null;

        foreach (string rawEntry in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string directory = rawEntry.Trim('"');
            if (directory.Length == 0 || !Path.IsPathFullyQualified(directory)) continue;
            try
            {
                string candidate = Path.Combine(directory, ExecutableFileName);
                if (TryGetQualifiedExistingPath(candidate, isDirectory: false, out string fullPath)) return fullPath;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Skip malformed PATH entries.
            }
        }

        return null;
    }

    /// <summary>Resolves the multimodal projector (<c>*mmproj*.gguf</c>) path from explicit configuration or sibling files next to <paramref name="modelPath"/>.</summary>
    /// <param name="modelPath">Fully qualified path to the primary GGUF model file.</param>
    /// <param name="configuredMmprojPath">Optional explicit fully qualified projector path override.</param>
    /// <returns>Full path to a matching projector file, or null when none exists.</returns>
    public static string? ResolveMmprojPath(string modelPath, string? configuredMmprojPath = null) =>
        ResolveMmprojPathInternal(modelPath, configuredMmprojPath, out _);

    /// <summary>Builds the verified Vulkan <c>llama-server.exe</c> command-line argument string including optional <c>--mmproj</c>.</summary>
    /// <param name="modelPath">Primary GGUF model path.</param>
    /// <param name="port">Loopback HTTP port.</param>
    /// <param name="contextLength">Context window token size.</param>
    /// <param name="gpuLayers">GPU layer count or <c>auto</c>.</param>
    /// <param name="cacheReuseTokens">Minimum prompt prefix tokens for KV reuse.</param>
    /// <param name="mmprojPath">Optional multimodal projector path.</param>
    /// <returns>Complete argument string ready for <see cref="ProcessStartInfo.Arguments"/>.</returns>
    public static string BuildLaunchArguments(string modelPath, int port, int contextLength, string gpuLayers, int cacheReuseTokens, string? mmprojPath = null)
    {
        int effectiveCtx = contextLength > 0 ? contextLength : DefaultContextSize;
        string effectiveLayers = string.IsNullOrWhiteSpace(gpuLayers) ? "auto" : gpuLayers.Trim();
        StringBuilder args = new();
        args.Append("-m \"").Append(modelPath).Append('"')
            .Append(" --host ").Append(LoopbackHost)
            .Append(" --port ").Append(port.ToString(CultureInfo.InvariantCulture))
            .Append(" -c ").Append(effectiveCtx.ToString(CultureInfo.InvariantCulture))
            .Append(" -ngl ").Append(effectiveLayers)
            .Append(" -np 1 --jinja --cache-reuse ").Append(Math.Max(0, cacheReuseTokens).ToString(CultureInfo.InvariantCulture))
            .Append(" --slots --reasoning-format deepseek");
        if (!string.IsNullOrWhiteSpace(mmprojPath)) args.Append(" --mmproj \"").Append(mmprojPath).Append('"');
        return args.ToString();
    }

    /// <summary>Scans the configured fully qualified GGUF directory and direct file list, skipping standalone <c>*mmproj*.gguf</c> files and linking matching projectors.</summary>
    /// <param name="directoryPath">Optional directory override.</param>
    /// <returns>Alphabetically sorted local GGUF model descriptors.</returns>
    public static IReadOnlyList<ModelDescriptor> ScanLocalGgufModels(string? directoryPath = null)
    {
        List<string> paths = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        string effectiveDir = string.IsNullOrWhiteSpace(directoryPath) ? Settings.GgufModelsDirectory.Value : directoryPath;

        if (TryGetQualifiedExistingPath(effectiveDir, isDirectory: true, out string qualifiedDir))
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(qualifiedDir, "*.gguf", SearchOption.AllDirectories))
                    AddCandidateModel(file, seen, paths);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log($"[LlamaServer] Failed scanning GGUF directory '{qualifiedDir}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }

        if (!string.IsNullOrWhiteSpace(Settings.DirectGgufFilePaths.Value))
        {
            foreach (string raw in Settings.DirectGgufFilePaths.Value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (TryGetQualifiedExistingPath(raw, isDirectory: false, out string qualifiedFile)) AddCandidateModel(qualifiedFile, seen, paths);
        }

        int ctx = Settings.LlamaContextLength.Value > 0 ? Settings.LlamaContextLength.Value : DefaultContextSize;
        List<ModelDescriptor> descriptors = [];
        foreach (string file in paths.OrderBy(static p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
        {
            string? mmproj = ResolveMmprojPathInternal(file, Settings.LlamaMmprojPath.Value, out string? mmprojError);
            if (mmprojError is not null)
                Log($"[LlamaServer] Projector discovery warning for '{file}': {mmprojError}", LogLevel.Warning, isRun: IsLogEnabled);
            descriptors.Add(new ModelDescriptor(file, Path.GetFileNameWithoutExtension(file), LlmProviderKind.LlamaCpp,
                ctx, DefaultMaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true, SupportsVision: mmproj is not null,
                LocalFilePath: file, MmprojFilePath: mmproj));
        }

        return descriptors;
    }

    /// <summary>Starts or reuses <c>llama-server.exe</c> for <paramref name="modelPath"/>, verifies <c>/health</c>, and probes <c>/props</c> and <c>/slots</c>.</summary>
    /// <param name="modelPath">Fully qualified path to the GGUF model to serve.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Tuple indicating readiness, discovered capabilities, and optional diagnostic error message.</returns>
    public async Task<(bool Ready, LlamaServerCapabilities? Capabilities, string? ErrorMessage)> EnsureServerRunningAsync(string modelPath, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string? executable = ResolveExecutablePath();
            if (string.IsNullOrWhiteSpace(executable)) return (false, null, "llama-server.exe path is not configured with a valid full path and was not found on PATH.");
            if (!TryGetQualifiedExistingPath(modelPath, isDirectory: false, out string fullModel)) return (false, null, $"GGUF model file must be a fully qualified existing path: '{modelPath}'.");

            string? mmproj = ResolveMmprojPathInternal(fullModel, Settings.LlamaMmprojPath.Value, out string? mmprojError);
            if (mmprojError is not null) return (false, null, mmprojError);

            int port = ResolvePort();
            string args = BuildLaunchArguments(fullModel, port, Settings.LlamaContextLength.Value, Settings.LlamaGpuLayers.Value, Settings.LlamaCacheReuseTokens.Value, mmproj);
            string signature = $"{executable}|{args}";

            if (IsProcessRunning && string.Equals(_activeLaunchSignature, signature, StringComparison.Ordinal))
            {
                if (await CheckHealthAsync(ct).WaitAsync(ct).ConfigureAwait(false))
                {
                    CurrentCapabilities ??= await ProbeCapabilitiesAsync(fullModel, mmproj, ct).WaitAsync(ct).ConfigureAwait(false);
                    return (true, CurrentCapabilities, null);
                }

                Log("[LlamaServer] Existing process failed /health check; restarting server.", LogLevel.Warning, isRun: IsLogEnabled);
            }

            await StopServerInternalAsync(ct).ConfigureAwait(false);
            ClearOutputBuffer();
            Process? process = LaunchServerProcess(executable, args, out string? launchError);
            if (process is null) return (false, null, launchError ?? "Failed to start llama-server.exe.");

            Volatile.Write(ref _runningProcess, process);
            _activeLaunchSignature = signature;
            Log($"[LlamaServer] Started PID={process.Id} port={port} mmproj={(mmproj is null ? "none" : Path.GetFileName(mmproj))}", isRun: IsLogEnabled);

            if (!await WaitForHealthAsync(process, ct).WaitAsync(ct).ConfigureAwait(false))
            {
                string tail = GetRecentOutputTail();
                await StopServerInternalAsync(ct).ConfigureAwait(false);
                return (false, null, string.IsNullOrWhiteSpace(tail) ? "llama-server.exe exited or failed health check." : $"llama-server.exe failed health check. Recent output:\n{tail}");
            }

            CurrentCapabilities = await ProbeCapabilitiesAsync(fullModel, mmproj, ct).WaitAsync(ct).ConfigureAwait(false);
            return (true, CurrentCapabilities, null);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>Probes <c>/health</c> to check whether a server instance is responding HTTP 200 with healthy status.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True when the server responds HTTP 200 containing <c>"ok"</c>.</returns>
    public async Task<bool> CheckHealthAsync(CancellationToken ct = default)
    {
        try
        {
            using HttpResponseMessage response = await SharedHttpClient.GetAsync($"{GetBaseUrl()}/health", ct).WaitAsync(HealthTimeout, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            string body = await response.Content.ReadAsStringAsync(ct).WaitAsync(HealthTimeout, ct).ConfigureAwait(false);
            return body.Contains("\"ok\"", StringComparison.OrdinalIgnoreCase);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log($"[LlamaServer] Health check probe failed: {ex.Message}", LogLevel.Debug, isRun: IsLogEnabled);
            return false;
        }
    }

    /// <summary>Persists KV cache slot 0 to <paramref name="fileName"/> via <c>POST /slots/0?action=save</c>.</summary>
    /// <param name="fileName">Slot cache filename recognized by <c>llama-server</c>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True when the server accepted the save operation.</returns>
    public Task<bool> SaveSlotStateAsync(string fileName, CancellationToken ct = default) => PostSlotActionAsync("save", fileName, ct);

    /// <summary>Restores KV cache slot 0 from <paramref name="fileName"/> via <c>POST /slots/0?action=restore</c>.</summary>
    /// <param name="fileName">Slot cache filename previously saved by <see cref="SaveSlotStateAsync"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>True when the server accepted the restore operation.</returns>
    public Task<bool> RestoreSlotStateAsync(string fileName, CancellationToken ct = default) => PostSlotActionAsync("restore", fileName, ct);

    /// <summary>Stops the managed <c>llama-server.exe</c> process tree if running.</summary>
    /// <param name="ct">Optional cancellation token bounding lock wait and process exit wait.</param>
    /// <returns>A task completing once the process is stopped and released.</returns>
    public async Task StopServerAsync(CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        try { await StopServerInternalAsync(ct).ConfigureAwait(false); }
        finally { _lifecycleGate.Release(); }
    }

    Process? LaunchServerProcess(string executable, string args, out string? errorMessage)
    {
        errorMessage = null;
        ProcessStartInfo startInfo = new()
        {
            FileName = executable, Arguments = args, WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        Process process = new() { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => AppendOutputLine(e.Data);
        process.ErrorDataReceived += (_, e) => AppendOutputLine(e.Data);
        try
        {
            if (!process.Start())
            {
                process.Dispose();
                errorMessage = "Process.Start returned false for llama-server.exe.";
                return null;
            }

            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            DesktopWindowBridge.RegisterChildProcess(process.Id);
            return process;
        }
        catch (Exception ex)
        {
            process.Dispose();
            errorMessage = $"Failed launching llama-server.exe: {ex.Message}";
            return null;
        }
    }

    static async Task<bool> PostSlotActionAsync(string action, string fileName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return false;
        string url = $"{GetBaseUrl()}/slots/0?action={action}";
        string payload = JsonSerializer.Serialize(new { filename = fileName.Trim() });
        try
        {
            return await Resilience.ExecuteResilientlyAsync(
                async attemptToken =>
                {
                    using StringContent content = new(payload, Encoding.UTF8, "application/json");
                    using HttpResponseMessage response = await SharedHttpClient.PostAsync(url, content, attemptToken).WaitAsync(attemptToken).ConfigureAwait(false);
                    if (response.IsSuccessStatusCode) return true;
                    if ((int)response.StatusCode >= 500)
                        throw new HttpRequestException($"llama-server slot {action} returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
                    Log($"[LlamaServer] Slot {action} rejected with HTTP {(int)response.StatusCode}.", LogLevel.Warning, isRun: IsLogEnabled);
                    return false;
                },
                shouldRetry: static ex => ex is HttpRequestException,
                cancellationToken: ct, retryCount: 1,
                attemptTimeout: TimeSpan.FromSeconds(30), totalTimeout: TimeSpan.FromSeconds(45),
                operationName: $"LlamaSlot_{action}").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log($"[LlamaServer] Slot {action} failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    async Task<bool> WaitForHealthAsync(Process process, CancellationToken ct)
    {
        try
        {
            return await Resilience.ExecuteResilientlyAsync(
                async attemptToken =>
                {
                    if (process.HasExited) return false;
                    if (await CheckHealthAsync(attemptToken).WaitAsync(attemptToken).ConfigureAwait(false)) return true;
                    throw new HttpRequestException("llama-server /health is not ready yet.");
                },
                shouldRetry: static ex => ex is HttpRequestException,
                cancellationToken: ct,
                retryCount: HealthPollRetryCount,
                attemptTimeout: TimeSpan.FromSeconds(10),
                totalTimeout: TimeSpan.FromSeconds(StartupTimeoutSeconds),
                retryDelay: TimeSpan.FromMilliseconds(HealthPollIntervalMs),
                operationName: nameof(WaitForHealthAsync)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutRejectedException or TimeoutException)
        {
            Log($"[LlamaServer] Startup health wait ended without healthy response: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    static async Task<LlamaServerCapabilities> ProbeCapabilitiesAsync(string modelPath, string? mmprojPath, CancellationToken ct)
    {
        int totalSlots = 1;
        int ctx = Settings.LlamaContextLength.Value > 0 ? Settings.LlamaContextLength.Value : DefaultContextSize;
        string alias = Path.GetFileNameWithoutExtension(modelPath);
        string chatFormat = string.Empty;
        bool supportsTools = false, supportsParallel = false, supportsReasoning = false, supportsVision = false;

        JsonNode? props = await FetchJsonNodeResilientAsync("/props", ct).ConfigureAwait(false);
        if (props is JsonObject propsObj)
        {
            supportsVision = !string.IsNullOrWhiteSpace(mmprojPath);
            if (propsObj["total_slots"] is JsonValue sv && sv.TryGetValue(out int sp)) totalSlots = sp;
            if (propsObj["default_generation_settings"]?["n_ctx"] is JsonValue cv && cv.TryGetValue(out int cp)) ctx = cp;
            if (TryReadString(propsObj, "model_alias") is { Length: > 0 } av) alias = av;
            if (propsObj["modalities"]?["vision"] is JsonValue vv && vv.TryGetValue(out bool vb)) supportsVision = vb;
            if (propsObj["chat_template_caps"] is JsonObject caps)
            {
                if (caps["supports_tools"] is JsonValue t && t.TryGetValue(out bool tb)) supportsTools = tb;
                if (caps["supports_parallel_tool_calls"] is JsonValue p && p.TryGetValue(out bool pb)) supportsParallel = pb;
                if (caps["supports_reasoning_effort"] is JsonValue r && r.TryGetValue(out bool rb)) supportsReasoning = rb;
            }
        }

        JsonNode? slots = await FetchJsonNodeResilientAsync("/slots", ct).ConfigureAwait(false);
        if (slots is JsonArray arr && arr.Count > 0 && arr[0]?["params"] is JsonObject paramsObj)
            chatFormat = TryReadString(paramsObj, "chat_format") ?? string.Empty;

        return new LlamaServerCapabilities(totalSlots, ctx, alias, chatFormat, supportsTools, supportsParallel, supportsReasoning, supportsVision);
    }

    static async Task<JsonNode?> FetchJsonNodeResilientAsync(string endpoint, CancellationToken ct)
    {
        try
        {
            return await Resilience.ExecuteResilientlyAsync(
                async attemptToken =>
                {
                    using HttpResponseMessage response = await SharedHttpClient.GetAsync($"{GetBaseUrl()}{endpoint}", attemptToken).WaitAsync(HealthTimeout, attemptToken).ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode)
                        throw new HttpRequestException($"llama-server {endpoint} returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
                    string body = await response.Content.ReadAsStringAsync(attemptToken).WaitAsync(HealthTimeout, attemptToken).ConfigureAwait(false);
                    return JsonNode.Parse(body);
                },
                shouldRetry: static ex => ex is HttpRequestException,
                cancellationToken: ct,
                retryCount: 1,
                attemptTimeout: HealthTimeout,
                totalTimeout: TimeSpan.FromSeconds(12),
                operationName: $"LlamaProbe_{endpoint.TrimStart('/')}").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Log($"[LlamaServer] {endpoint} probe failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return null;
        }
    }

    async Task StopServerInternalAsync(CancellationToken ct)
    {
        Process? process = Interlocked.Exchange(ref _runningProcess, null);
        _activeLaunchSignature = null;
        CurrentCapabilities = null;
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using CancellationTokenSource waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                waitCts.CancelAfter(GracefulExitWaitMs);
                await process.WaitForExitAsync(waitCts.Token).WaitAsync(waitCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log($"[LlamaServer] Error stopping server process: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); }
        finally { process.Dispose(); }
    }

    static string? ResolveMmprojPathInternal(string modelPath, string? configuredMmprojPath, out string? errorMessage)
    {
        errorMessage = null;
        if (TryGetQualifiedExistingPath(configuredMmprojPath, isDirectory: false, out string explicitPath)) return explicitPath;
        if (string.IsNullOrWhiteSpace(modelPath) || !Path.IsPathFullyQualified(modelPath)) return null;
        if (!TryGetQualifiedExistingPath(Path.GetDirectoryName(modelPath), isDirectory: true, out string qualifiedDir)) return null;

        string[] candidates;
        try
        {
            candidates = [.. Directory.GetFiles(qualifiedDir, "*.gguf").Where(static file => Path.GetFileName(file).Contains(MmprojMarker, StringComparison.OrdinalIgnoreCase))];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errorMessage = $"Failed scanning mmproj files in '{qualifiedDir}': {ex.Message}";
            Log($"[LlamaServer] {errorMessage}", LogLevel.Warning, isRun: IsLogEnabled);
            return null;
        }

        if (candidates.Length == 0) return null;
        HashSet<string> modelTokens = TokenizeStem(Path.GetFileNameWithoutExtension(modelPath));
        string best = candidates
            .OrderByDescending(file => CountSharedTokens(modelTokens, Path.GetFileNameWithoutExtension(file)))
            .ThenBy(static file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
            .First();
        return Path.GetFullPath(best);
    }

    internal static string? ResolveExecutablePath() =>
        TryGetQualifiedExistingPath(Settings.LlamaServerExecutablePath.Value, isDirectory: false, out string configuredPath)
            ? configuredPath
            : TryDetectExecutableInPath();

    static bool TryGetQualifiedExistingPath(string? rawPath, bool isDirectory, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath)) return false;
        string trimmed = rawPath.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(trimmed)) return false;
        try
        {
            string candidate = Path.GetFullPath(trimmed);
            bool exists = isDirectory ? Directory.Exists(candidate) : File.Exists(candidate);
            if (!exists) return false;
            fullPath = candidate;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Log($"[LlamaServer] Invalid {(isDirectory ? "directory" : "file")} path '{trimmed}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    void AppendOutputLine(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        lock (_outputLock)
        {
            if (_recentOutputLines.Count >= MaximumBufferedLogLines) _recentOutputLines.Dequeue();
            _recentOutputLines.Enqueue(line);
        }
    }

    void ClearOutputBuffer() { lock (_outputLock) _recentOutputLines.Clear(); }
    string GetRecentOutputTail() { lock (_outputLock) return string.Join(Environment.NewLine, _recentOutputLines); }

    static void AddCandidateModel(string filePath, HashSet<string> seen, List<string> paths)
    {
        if (!Path.IsPathFullyQualified(filePath)) return;
        string full = Path.GetFullPath(filePath);
        if (!Path.GetFileName(full).Contains(MmprojMarker, StringComparison.OrdinalIgnoreCase) && seen.Add(full)) paths.Add(full);
    }

    static string? TryReadString(JsonObject node, string propertyName) =>
        node[propertyName] is JsonValue value && value.TryGetValue(out string? parsed) ? parsed : null;

    static HashSet<string> TokenizeStem(string stem) =>
        [.. stem.ToLowerInvariant().Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    static int CountSharedTokens(HashSet<string> modelTokens, string mmprojStem) =>
        TokenizeStem(mmprojStem).Count(token => token != MmprojMarker && modelTokens.Contains(token));
}
