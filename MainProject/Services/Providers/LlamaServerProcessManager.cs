using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Platform;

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
    const int GracefulExitWaitMs = 2000;

    /// <summary>Shared singleton instance.</summary>
    public static readonly LlamaServerProcessManager Shared = new();

    static readonly HttpClient SharedHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    readonly Lock _outputLock = new();
    readonly Queue<string> _recentOutputLines = new();
    Process? _runningProcess;
    string? _activeLaunchSignature;

    /// <summary>Gets capabilities discovered from the most recently started or probed server instance.</summary>
    public LlamaServerCapabilities? CurrentCapabilities { get; private set; }

    /// <summary>Gets whether the managed <c>llama-server.exe</c> process is currently alive.</summary>
    public bool IsProcessRunning => _runningProcess is { HasExited: false };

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

    /// <summary>Searches <c>PATH</c> for <c>llama-server.exe</c>.</summary>
    /// <returns>Full path to the executable when found; otherwise null.</returns>
    public static string? TryDetectExecutableInPath()
    {
        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar)) return null;

        foreach (string rawEntry in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string directory = rawEntry.Trim('"');
            if (directory.Length == 0) continue;
            try
            {
                string candidate = Path.Combine(directory, ExecutableFileName);
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Skip malformed PATH entries.
            }
        }

        return null;
    }

    /// <summary>Resolves the multimodal projector (<c>*mmproj*.gguf</c>) path from explicit configuration or sibling files next to <paramref name="modelPath"/>.</summary>
    /// <param name="modelPath">Path to the primary GGUF model file.</param>
    /// <param name="configuredMmprojPath">Optional explicit projector path override.</param>
    /// <returns>Full path to a matching projector file, or null when none exists.</returns>
    public static string? ResolveMmprojPath(string modelPath, string? configuredMmprojPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredMmprojPath) && File.Exists(configuredMmprojPath))
            return Path.GetFullPath(configuredMmprojPath);

        string? directory = string.IsNullOrWhiteSpace(modelPath) ? null : Path.GetDirectoryName(modelPath);
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) return null;

        string[] candidates;
        try
        {
            candidates = Directory.GetFiles(directory, "*.gguf")
                .Where(static file => Path.GetFileName(file).Contains(MmprojMarker, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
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

    /// <summary>Scans the configured GGUF directory and direct file list, skipping standalone <c>*mmproj*.gguf</c> files and linking matching projectors.</summary>
    /// <param name="directoryPath">Optional directory override.</param>
    /// <returns>Alphabetically sorted local GGUF model descriptors.</returns>
    public static IReadOnlyList<ModelDescriptor> ScanLocalGgufModels(string? directoryPath = null)
    {
        List<string> paths = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        string effectiveDir = string.IsNullOrWhiteSpace(directoryPath) ? Settings.GgufModelsDirectory.Value : directoryPath;

        if (!string.IsNullOrWhiteSpace(effectiveDir) && Directory.Exists(effectiveDir))
        {
            try
            {
                foreach (string file in Directory.EnumerateFiles(effectiveDir, "*.gguf", SearchOption.AllDirectories))
                    AddCandidateModel(file, seen, paths);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log($"[LlamaServer] Failed scanning GGUF directory '{effectiveDir}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }

        if (!string.IsNullOrWhiteSpace(Settings.DirectGgufFilePaths.Value))
        {
            foreach (string raw in Settings.DirectGgufFilePaths.Value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (File.Exists(raw)) AddCandidateModel(raw, seen, paths);
        }

        int ctx = Settings.LlamaContextLength.Value > 0 ? Settings.LlamaContextLength.Value : DefaultContextSize;
        List<ModelDescriptor> descriptors = [];
        foreach (string file in paths.OrderBy(static p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
        {
            string? mmproj = ResolveMmprojPath(file, Settings.LlamaMmprojPath.Value);
            descriptors.Add(new ModelDescriptor(file, Path.GetFileNameWithoutExtension(file), LlmProviderKind.LlamaCpp,
                ctx, DefaultMaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true, SupportsVision: mmproj is not null,
                LocalFilePath: file, MmprojFilePath: mmproj));
        }

        return descriptors;
    }

    /// <summary>Starts or reuses <c>llama-server.exe</c> for <paramref name="modelPath"/>, waits for <c>/health</c>, and probes <c>/props</c> and <c>/slots</c>.</summary>
    /// <param name="modelPath">Path to the GGUF model to serve.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Tuple indicating readiness, discovered capabilities, and optional diagnostic error message.</returns>
    public async Task<(bool Ready, LlamaServerCapabilities? Capabilities, string? ErrorMessage)> EnsureServerRunningAsync(string modelPath, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string? executable = ResolveExecutablePath();
            if (string.IsNullOrWhiteSpace(executable)) return (false, null, "llama-server.exe path is not configured and was not found on PATH.");
            if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath)) return (false, null, $"GGUF model file not found: '{modelPath}'.");

            string fullModel = Path.GetFullPath(modelPath);
            string? mmproj = ResolveMmprojPath(fullModel, Settings.LlamaMmprojPath.Value);
            int port = ResolvePort();
            string args = BuildLaunchArguments(fullModel, port, Settings.LlamaContextLength.Value, Settings.LlamaGpuLayers.Value, Settings.LlamaCacheReuseTokens.Value, mmproj);
            string signature = $"{executable}|{args}";

            if (IsProcessRunning && string.Equals(_activeLaunchSignature, signature, StringComparison.Ordinal))
            {
                CurrentCapabilities ??= await ProbeCapabilitiesAsync(fullModel, mmproj, ct).ConfigureAwait(false);
                return (true, CurrentCapabilities, null);
            }

            await StopServerInternalAsync().ConfigureAwait(false);
            ClearOutputBuffer();

            ProcessStartInfo startInfo = new()
            {
                FileName = executable, Arguments = args, WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
            };
            Process process = new() { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => AppendOutputLine(e.Data);
            process.ErrorDataReceived += (_, e) => AppendOutputLine(e.Data);
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            DesktopWindowBridge.RegisterChildProcess(process.Id);

            _runningProcess = process;
            _activeLaunchSignature = signature;
            Log($"[LlamaServer] Started PID={process.Id} port={port} mmproj={(mmproj is null ? "none" : Path.GetFileName(mmproj))}", isRun: IsLogEnabled);

            if (!await WaitForHealthAsync(process, ct).ConfigureAwait(false))
            {
                string tail = GetRecentOutputTail();
                await StopServerInternalAsync().ConfigureAwait(false);
                return (false, null, string.IsNullOrWhiteSpace(tail) ? "llama-server.exe exited or failed health check." : $"llama-server.exe failed health check. Recent output:\n{tail}");
            }

            CurrentCapabilities = await ProbeCapabilitiesAsync(fullModel, mmproj, ct).ConfigureAwait(false);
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
            using HttpResponseMessage response = await SharedHttpClient.GetAsync($"{GetBaseUrl()}/health", ct).WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return false;
            string body = await response.Content.ReadAsStringAsync(ct).WaitAsync(ct).ConfigureAwait(false);
            return body.Contains("\"ok\"", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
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
    public async Task StopServerAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try { await StopServerInternalAsync().ConfigureAwait(false); }
        finally { _lifecycleGate.Release(); }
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
                    return response.IsSuccessStatusCode;
                },
                shouldRetry: static ex => ex is HttpRequestException,
                cancellationToken: ct, retryCount: 1,
                attemptTimeout: TimeSpan.FromSeconds(30), totalTimeout: TimeSpan.FromSeconds(45),
                operationName: $"LlamaSlot_{action}").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log($"[LlamaServer] Slot {action} failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    async Task<bool> WaitForHealthAsync(Process process, CancellationToken ct)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(StartupTimeoutSeconds))
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited) return false;
            if (await CheckHealthAsync(ct).ConfigureAwait(false)) return true;
            await Task.Delay(HealthPollIntervalMs, ct).ConfigureAwait(false);
        }

        return false;
    }

    static async Task<LlamaServerCapabilities> ProbeCapabilitiesAsync(string modelPath, string? mmprojPath, CancellationToken ct)
    {
        int totalSlots = 1;
        int ctx = Settings.LlamaContextLength.Value > 0 ? Settings.LlamaContextLength.Value : DefaultContextSize;
        string alias = Path.GetFileNameWithoutExtension(modelPath);
        string chatFormat = string.Empty;
        bool supportsTools = true, supportsParallel = false, supportsReasoning = true;
        bool supportsVision = !string.IsNullOrWhiteSpace(mmprojPath);

        try
        {
            using HttpResponseMessage propsResp = await SharedHttpClient.GetAsync($"{GetBaseUrl()}/props", ct).WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (propsResp.IsSuccessStatusCode && JsonNode.Parse(await propsResp.Content.ReadAsStringAsync(ct).WaitAsync(ct).ConfigureAwait(false)) is JsonNode props)
            {
                if (props["total_slots"] is JsonValue sv && sv.TryGetValue(out int sp)) totalSlots = sp;
                if (props["default_generation_settings"]?["n_ctx"] is JsonValue cv && cv.TryGetValue(out int cp)) ctx = cp;
                if (props["model_alias"]?.GetValue<string>() is { Length: > 0 } av) alias = av;
                if (props["modalities"]?["vision"] is JsonValue vv && vv.TryGetValue(out bool vb)) supportsVision = vb;
                if (props["chat_template_caps"] is JsonObject caps)
                {
                    if (caps["supports_tools"] is JsonValue t && t.TryGetValue(out bool tb)) supportsTools = tb;
                    if (caps["supports_parallel_tool_calls"] is JsonValue p && p.TryGetValue(out bool pb)) supportsParallel = pb;
                    if (caps["supports_reasoning_effort"] is JsonValue r && r.TryGetValue(out bool rb)) supportsReasoning = rb;
                }
            }
        }
        catch (Exception ex) { Log($"[LlamaServer] /props probe failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); }

        try
        {
            using HttpResponseMessage slotsResp = await SharedHttpClient.GetAsync($"{GetBaseUrl()}/slots", ct).WaitAsync(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            if (slotsResp.IsSuccessStatusCode && JsonNode.Parse(await slotsResp.Content.ReadAsStringAsync(ct).WaitAsync(ct).ConfigureAwait(false)) is JsonArray arr && arr.Count > 0)
                chatFormat = arr[0]?["params"]?["chat_format"]?.GetValue<string>() ?? string.Empty;
        }
        catch (Exception ex) { Log($"[LlamaServer] /slots probe failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); }

        return new LlamaServerCapabilities(totalSlots, ctx, alias, chatFormat, supportsTools, supportsParallel, supportsReasoning, supportsVision);
    }

    async Task StopServerInternalAsync()
    {
        Process? process = _runningProcess;
        _runningProcess = null;
        _activeLaunchSignature = null;
        CurrentCapabilities = null;
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                using CancellationTokenSource waitCts = new(GracefulExitWaitMs);
                await process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) { Log($"[LlamaServer] Error stopping server process: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); }
        finally { process.Dispose(); }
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

    static string? ResolveExecutablePath()
    {
        string configured = Settings.LlamaServerExecutablePath.Value;
        return !string.IsNullOrWhiteSpace(configured) && File.Exists(configured) ? Path.GetFullPath(configured) : TryDetectExecutableInPath();
    }

    static void AddCandidateModel(string filePath, HashSet<string> seen, List<string> paths)
    {
        string full = Path.GetFullPath(filePath);
        if (!Path.GetFileName(full).Contains(MmprojMarker, StringComparison.OrdinalIgnoreCase) && seen.Add(full)) paths.Add(full);
    }

    static HashSet<string> TokenizeStem(string stem) =>
        [.. stem.ToLowerInvariant().Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    static int CountSharedTokens(HashSet<string> modelTokens, string mmprojStem) =>
        TokenizeStem(mmprojStem).Count(token => token != MmprojMarker && modelTokens.Contains(token));
}
