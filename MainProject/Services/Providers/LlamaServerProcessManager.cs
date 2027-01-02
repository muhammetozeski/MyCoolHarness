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
/// Manages the local loopback <c>llama-server.exe</c> child process with multi-engine CUDA/Vulkan VRAM fit and failover,
/// discovers valid GGUF and matching <c>*mmproj*.gguf</c> files, probes <c>/health</c>/<c>/props</c>/<c>/slots</c>, and persists KV slot state.
/// </summary>
public sealed class LlamaServerProcessManager
{
    const bool IsLogEnabled = true;
    const string LoopbackHost = "127.0.0.1";
    const int DefaultPort = 11435;
    const int MinimumValidPort = 1024;
    const int MaximumValidPort = 65535;
    const int DefaultContextSize = 16384;
    const int ConservativeContextCap = 8192;
    const int DefaultMaxOutputTokens = 8192;
    const int FitContextFloor = 4096;
    const int CudaFitTargetMiB = 384;
    const int VulkanFitTargetMiB = 768;
    const int ConservativeFitTargetMiB = 1152;
    const int MaximumLaunchAttempts = 4;
    const int MaximumBufferedLogLines = 80;
    const int HealthPollIntervalMs = 250;
    const int StartupTimeoutSeconds = 180;
    const int HealthCheckTimeoutSeconds = 5;
    const int GracefulExitWaitMs = 2000;

    /// <summary>Shared singleton instance.</summary>
    public static readonly LlamaServerProcessManager Shared = new();

    static readonly HttpClient SharedHttpClient = new() { Timeout = Timeout.InfiniteTimeSpan };
    static readonly TimeSpan HealthTimeout = TimeSpan.FromSeconds(HealthCheckTimeoutSeconds);
    readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    readonly Lock _outputLock = new();
    readonly Queue<string> _recentOutputLines = new();
    Process? _runningProcess;
    string? _activeRequestKey;

    /// <summary>Gets capabilities discovered from the most recently started or probed server instance.</summary>
    public LlamaServerCapabilities? CurrentCapabilities { get; private set; }

    /// <summary>Gets whether the manager is currently launching or probing a <c>llama-server.exe</c> instance.</summary>
    public bool IsStarting { get; private set; }

    /// <summary>Gets whether the managed <c>llama-server.exe</c> instance passed its latest health verification.</summary>
    public bool IsHealthy { get; private set; }

    /// <summary>Gets a short description of the active engine backend and launch stage.</summary>
    public string ActiveBackendSummary { get; private set; } = string.Empty;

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

    /// <summary>Discovers all available local <c>llama-server.exe</c> engines across configured paths, PATH, and standard tool roots.</summary>
    /// <returns>Ordered list of discovered engine descriptors.</returns>
    public static IReadOnlyList<LlamaEngineCandidate> GetAvailableEngines() => LlamaServerDeviceProbe.DiscoverEngines();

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
    public static string? TryDetectExecutableInPath() => LlamaServerDeviceProbe.TryDetectExecutableInPath();

    /// <summary>Resolves the multimodal projector (<c>*mmproj*.gguf</c>) path from explicit configuration or sibling files next to <paramref name="modelPath"/>.</summary>
    /// <param name="modelPath">Fully qualified path to the primary GGUF model file.</param>
    /// <param name="configuredMmprojPath">Optional explicit fully qualified projector path override.</param>
    /// <returns>Full path to a matching projector file, or null when none exists.</returns>
    public static string? ResolveMmprojPath(string modelPath, string? configuredMmprojPath = null) =>
        LlamaServerDeviceProbe.ResolveMmprojPathInternal(modelPath, configuredMmprojPath, out _);

    /// <summary>Builds the <c>llama-server.exe</c> command-line argument string with VRAM auto-fit, KV quantization, and optional <c>--mmproj</c>.</summary>
    /// <param name="modelPath">Primary GGUF model path.</param>
    /// <param name="port">Loopback HTTP port.</param>
    /// <param name="contextLength">Context window token size.</param>
    /// <param name="gpuLayers">Explicit GPU layer count or <c>auto</c> to enable dynamic VRAM fitting.</param>
    /// <param name="cacheReuseTokens">Minimum prompt prefix tokens for KV reuse.</param>
    /// <param name="mmprojPath">Optional multimodal projector path.</param>
    /// <param name="fitTargetMiB">Optional free VRAM margin in MiB passed to <c>--fit-target</c> when auto-fit is active.</param>
    /// <param name="kvCacheType">KV cache quantization type (e.g. <c>q8_0</c> or <c>q4_0</c>) applied during auto-fit.</param>
    /// <param name="explicitDevice">Optional explicit device flag passed to <c>--device</c>; omit when <c>GGML_VK_VISIBLE_DEVICES</c> is set.</param>
    /// <returns>Complete argument string ready for <see cref="ProcessStartInfo.Arguments"/>.</returns>
    public static string BuildLaunchArguments(
        string modelPath, int port, int contextLength, string gpuLayers, int cacheReuseTokens,
        string? mmprojPath = null, int fitTargetMiB = 0, string kvCacheType = "q8_0", string? explicitDevice = null)
    {
        int effectiveCtx = contextLength > 0 ? contextLength : DefaultContextSize;
        string trimmedLayers = (gpuLayers ?? string.Empty).Trim();
        bool isAutoFit = string.IsNullOrWhiteSpace(trimmedLayers) || string.Equals(trimmedLayers, "auto", StringComparison.OrdinalIgnoreCase);

        StringBuilder args = new();
        args.Append("-m \"").Append(modelPath).Append('"')
            .Append(" --host ").Append(LoopbackHost)
            .Append(" --port ").Append(port.ToString(CultureInfo.InvariantCulture))
            .Append(" -c ").Append(effectiveCtx.ToString(CultureInfo.InvariantCulture));
        if (isAutoFit)
        {
            args.Append(" --fit on --fit-ctx ").Append(FitContextFloor.ToString(CultureInfo.InvariantCulture))
                .Append(" --batch-size 512 --ubatch-size 256 --flash-attn on");
            if (fitTargetMiB > 0) args.Append(" --fit-target ").Append(fitTargetMiB.ToString(CultureInfo.InvariantCulture));
            if (!string.IsNullOrWhiteSpace(kvCacheType)) { string kv = kvCacheType.Trim(); args.Append(" -ctk ").Append(kv).Append(" -ctv ").Append(kv); }
        }
        else { args.Append(" -ngl ").Append(trimmedLayers).Append(" --fit off"); }

        if (!string.IsNullOrWhiteSpace(explicitDevice)) args.Append(" --device ").Append(explicitDevice.Trim());
        args.Append(" -np 1 --jinja --cache-reuse ").Append(Math.Max(0, cacheReuseTokens).ToString(CultureInfo.InvariantCulture))
            .Append(" --slots --reasoning-format deepseek");
        if (!string.IsNullOrWhiteSpace(mmprojPath)) args.Append(" --mmproj \"").Append(mmprojPath).Append('"');
        return args.ToString();
    }

    /// <summary>Scans the configured fully qualified GGUF directory and direct file list, skipping invalid stubs, shards, and standalone <c>*mmproj*.gguf</c> files.</summary>
    /// <param name="directoryPath">Optional directory override.</param>
    /// <returns>Alphabetically sorted local GGUF model descriptors.</returns>
    public static IReadOnlyList<ModelDescriptor> ScanLocalGgufModels(string? directoryPath = null)
    {
        List<string> paths = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        string effectiveDir = string.IsNullOrWhiteSpace(directoryPath) ? Settings.GgufModelsDirectory.Value : directoryPath;

        if (LlamaServerDeviceProbe.TryGetQualifiedExistingPath(effectiveDir, isDirectory: true, out string qualifiedDir))
        {
            try { foreach (string file in Directory.EnumerateFiles(qualifiedDir, "*.gguf", SearchOption.AllDirectories)) AddCandidateModel(file, seen, paths); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log($"[LlamaServer] Failed scanning GGUF directory '{qualifiedDir}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            }
        }
        if (!string.IsNullOrWhiteSpace(Settings.DirectGgufFilePaths.Value))
        {
            foreach (string raw in Settings.DirectGgufFilePaths.Value.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (LlamaServerDeviceProbe.TryGetQualifiedExistingPath(raw, isDirectory: false, out string qualifiedFile)) AddCandidateModel(qualifiedFile, seen, paths);
        }

        int ctx = Settings.LlamaContextLength.Value > 0 ? Settings.LlamaContextLength.Value : DefaultContextSize;
        List<ModelDescriptor> descriptors = [];
        foreach (string file in paths.OrderBy(static p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase))
        {
            string? mmproj = LlamaServerDeviceProbe.ResolveMmprojPathInternal(file, Settings.LlamaMmprojPath.Value, out string? mmprojError);
            if (mmprojError is not null) Log($"[LlamaServer] Projector discovery warning for '{file}': {mmprojError}", LogLevel.Warning, isRun: IsLogEnabled);
            descriptors.Add(new ModelDescriptor(file, Path.GetFileNameWithoutExtension(file), LlmProviderKind.LlamaCpp,
                ctx, DefaultMaxOutputTokens, SupportsThinking: true, SupportsNativeTools: true, SupportsVision: mmproj is not null,
                LocalFilePath: file, MmprojFilePath: mmproj));
        }
        return descriptors;
    }

    /// <summary>Starts or reuses <c>llama-server.exe</c> for <paramref name="modelPath"/> using multi-stage GPU-first failover, verifies <c>/health</c>, and probes capabilities.</summary>
    /// <param name="modelPath">Fully qualified path to the GGUF model to serve.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Tuple indicating readiness, discovered capabilities, and optional diagnostic error message.</returns>
    public async Task<(bool Ready, LlamaServerCapabilities? Capabilities, string? ErrorMessage)> EnsureServerRunningAsync(string modelPath, CancellationToken ct = default)
    {
        await _lifecycleGate.WaitAsync(ct).WaitAsync(ct).ConfigureAwait(false);
        IsStarting = true;
        try
        {
            if (!LlamaServerDeviceProbe.TryGetQualifiedExistingPath(modelPath, isDirectory: false, out string fullModel))
                return (false, null, $"GGUF model file must be a fully qualified existing path: '{modelPath}'.");

            string? mmproj = LlamaServerDeviceProbe.ResolveMmprojPathInternal(fullModel, Settings.LlamaMmprojPath.Value, out string? mmprojError);
            if (mmprojError is not null) return (false, null, mmprojError);

            int port = ResolvePort();
            string requestKey = $"{fullModel}|{port}|{Settings.LlamaContextLength.Value}|{Settings.LlamaGpuLayers.Value}|{Settings.LlamaCacheReuseTokens.Value}|{mmproj}|{Settings.LlamaServerExecutablePath.Value}";
            if (IsProcessRunning && string.Equals(_activeRequestKey, requestKey, StringComparison.Ordinal))
            {
                if (await CheckHealthAsync(ct).WaitAsync(ct).ConfigureAwait(false))
                {
                    CurrentCapabilities ??= await ProbeCapabilitiesAsync(fullModel, mmproj, ct).WaitAsync(ct).ConfigureAwait(false);
                    IsHealthy = true;
                    return (true, CurrentCapabilities, null);
                }
                Log("[LlamaServer] Existing process failed /health check; restarting server.", LogLevel.Warning, isRun: IsLogEnabled);
            }

            List<LaunchPlan> plans = BuildLaunchPlans(fullModel, port, mmproj);
            if (plans.Count == 0)
                return (false, null, "No valid llama-server.exe binary found via Settings, PATH, or local engine discovery.");

            string lastError = "llama-server.exe failed all launch stages.";
            for (int i = 0; i < plans.Count; i++)
            {
                LaunchPlan plan = plans[i];
                (bool ok, string? stageError) = await TryExecuteLaunchPlanAsync(plan, i + 1, plans.Count, port, mmproj, ct).ConfigureAwait(false);
                if (ok)
                {
                    CurrentCapabilities = await ProbeCapabilitiesAsync(fullModel, mmproj, ct).WaitAsync(ct).ConfigureAwait(false);
                    _activeRequestKey = requestKey;
                    IsHealthy = true;
                    ActiveBackendSummary = $"{plan.Engine.BackendKind} ({plan.StageLabel})";
                    return (true, CurrentCapabilities, null);
                }
                lastError = stageError ?? lastError;
                if (i + 1 < plans.Count)
                    Log($"[LlamaServer] Stage {i + 1}/{plans.Count} ({plan.StageLabel} / {plan.Engine.BackendKind}) failed; failing over to stage {i + 2} ({plans[i + 1].StageLabel} / {plans[i + 1].Engine.BackendKind}).", LogLevel.Warning, isRun: IsLogEnabled);
            }

            IsHealthy = false;
            ActiveBackendSummary = string.Empty;
            return (false, null, lastError);
        }
        finally { IsStarting = false; _lifecycleGate.Release(); }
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
            bool healthy = body.Contains("\"ok\"", StringComparison.OrdinalIgnoreCase);
            IsHealthy = healthy;
            return healthy;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log($"[LlamaServer] Health check probe failed: {ex.Message}", LogLevel.Debug, isRun: IsLogEnabled); return false; }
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

    internal static string? ResolveExecutablePath(string? modelPath = null)
    {
        if (LlamaServerDeviceProbe.TryGetQualifiedExistingPath(Settings.LlamaServerExecutablePath.Value, isDirectory: false, out string configuredPath))
            return configuredPath;
        IReadOnlyList<LlamaEngineCandidate> discovered = LlamaServerDeviceProbe.DiscoverEngines(modelPath);
        return discovered.Count > 0 ? discovered[0].ExecutablePath : TryDetectExecutableInPath();
    }

    async Task<(bool Ready, string? ErrorMessage)> TryExecuteLaunchPlanAsync(
        LaunchPlan plan, int stageNumber, int totalStages, int port, string? mmproj, CancellationToken ct)
    {
        await StopServerInternalAsync(ct).ConfigureAwait(false);
        ClearOutputBuffer();
        Process? process = LaunchServerProcess(plan.Engine.ExecutablePath, plan.Arguments, plan.VulkanVisibleDeviceIndex, out string? launchError);
        if (process is null) return (false, launchError ?? $"Failed to start {plan.Engine.ExecutablePath}.");

        Volatile.Write(ref _runningProcess, process);
        string vkLabel = plan.VulkanVisibleDeviceIndex is int idx ? $" GGML_VK_VISIBLE_DEVICES={idx}" : string.Empty;
        Log($"[LlamaServer] Stage {stageNumber}/{totalStages} ({plan.StageLabel}): PID={process.Id} backend={plan.Engine.BackendKind} port={port}{vkLabel} mmproj={(mmproj is null ? "none" : Path.GetFileName(mmproj))}", isRun: IsLogEnabled);

        if (await WaitForHealthAsync(process, ct).WaitAsync(ct).ConfigureAwait(false)) return (true, null);

        string tail = GetRecentOutputTail();
        await StopServerInternalAsync(ct).ConfigureAwait(false);
        return (false, string.IsNullOrWhiteSpace(tail)
            ? $"llama-server.exe ({plan.Engine.BackendKind}, {plan.StageLabel}) exited or failed health check."
            : $"llama-server.exe ({plan.Engine.BackendKind}, {plan.StageLabel}) failed health check. Recent output:\n{tail}");
    }

    static List<LaunchPlan> BuildLaunchPlans(string fullModel, int port, string? mmproj)
    {
        IReadOnlyList<LlamaEngineCandidate> discovered = LlamaServerDeviceProbe.DiscoverEngines(fullModel);
        LlamaEngineCandidate? primary = LlamaServerDeviceProbe.TryGetQualifiedExistingPath(Settings.LlamaServerExecutablePath.Value, isDirectory: false, out string configuredExe)
            ? discovered.FirstOrDefault(e => string.Equals(e.ExecutablePath, configuredExe, StringComparison.OrdinalIgnoreCase)) ?? LlamaServerDeviceProbe.ClassifyEngine(configuredExe)
            : discovered.FirstOrDefault();
        if (primary is null) return [];

        string configuredLayers = (Settings.LlamaGpuLayers.Value ?? string.Empty).Trim();
        bool isAutoGpu = string.IsNullOrWhiteSpace(configuredLayers) || string.Equals(configuredLayers, "auto", StringComparison.OrdinalIgnoreCase);
        bool isExplicitCpu = string.Equals(configuredLayers, "0", StringComparison.Ordinal);
        int ctx = Settings.LlamaContextLength.Value > 0 ? Settings.LlamaContextLength.Value : DefaultContextSize;
        int cacheReuse = Settings.LlamaCacheReuseTokens.Value;
        List<LaunchPlan> plans = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        int primaryFit = string.Equals(primary.BackendKind, LlamaServerDeviceProbe.BackendCuda, StringComparison.OrdinalIgnoreCase) ? CudaFitTargetMiB : VulkanFitTargetMiB;
        string primaryArgs = isAutoGpu
            ? BuildLaunchArguments(fullModel, port, ctx, "auto", cacheReuse, mmproj, primaryFit, "q8_0")
            : BuildLaunchArguments(fullModel, port, ctx, configuredLayers, cacheReuse, mmproj);
        TryAddPlan(plans, seen, new LaunchPlan(primary, primaryArgs, isExplicitCpu ? null : ResolvePreferredVulkanIndex(primary), "Primary"));

        if (!isExplicitCpu)
        {
            LlamaEngineCandidate? altCuda = discovered.FirstOrDefault(e =>
                string.Equals(e.BackendKind, LlamaServerDeviceProbe.BackendCuda, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(e.ExecutablePath, primary.ExecutablePath, StringComparison.OrdinalIgnoreCase));
            if (altCuda is not null)
                TryAddPlan(plans, seen, new LaunchPlan(altCuda, BuildLaunchArguments(fullModel, port, ctx, "auto", cacheReuse, mmproj, CudaFitTargetMiB, "q8_0"), null, "CUDA Failover"));

            LlamaEngineCandidate? bestGpu = discovered.FirstOrDefault(static e => string.Equals(e.BackendKind, LlamaServerDeviceProbe.BackendCuda, StringComparison.OrdinalIgnoreCase))
                ?? (!string.Equals(primary.BackendKind, LlamaServerDeviceProbe.BackendCpu, StringComparison.OrdinalIgnoreCase) ? primary : null);
            if (bestGpu is not null)
                TryAddPlan(plans, seen, new LaunchPlan(bestGpu, BuildLaunchArguments(fullModel, port, Math.Min(ctx, ConservativeContextCap), "auto", cacheReuse, mmproj, ConservativeFitTargetMiB, "q4_0"), ResolvePreferredVulkanIndex(bestGpu), "Conservative GPU Fit"));

            TryAddPlan(plans, seen, new LaunchPlan(primary, BuildLaunchArguments(fullModel, port, Math.Min(ctx, ConservativeContextCap), "0", cacheReuse, mmproj), null, "CPU Fallback"));
        }

        return plans.Count > MaximumLaunchAttempts ? plans.GetRange(0, MaximumLaunchAttempts) : plans;
    }

    static int? ResolvePreferredVulkanIndex(LlamaEngineCandidate engine)
    {
        int? vulkanIndex = LlamaServerDeviceProbe.ResolveVulkanDeviceIndex(engine);
        if (vulkanIndex is not null)
        {
            LlamaGpuDeviceInfo? chosen = LlamaServerDeviceProbe.SelectPreferredDevice(LlamaServerDeviceProbe.ProbeDevices(engine.ExecutablePath));
            if (chosen is not null)
                Log($"[LlamaServer] Selected discrete GPU '{chosen.DeviceId}: {chosen.Description}' for {engine.DisplayLabel}.", LogLevel.Debug, isRun: IsLogEnabled);
        }
        return vulkanIndex;
    }

    static void TryAddPlan(List<LaunchPlan> plans, HashSet<string> seen, LaunchPlan plan)
    {
        if (seen.Add($"{plan.Engine.ExecutablePath}|{plan.Arguments}|{plan.VulkanVisibleDeviceIndex}")) plans.Add(plan);
    }

    Process? LaunchServerProcess(string executable, string args, int? vulkanVisibleDeviceIndex, out string? errorMessage)
    {
        errorMessage = null;
        ProcessStartInfo startInfo = new()
        {
            FileName = executable, Arguments = args, WorkingDirectory = Path.GetDirectoryName(executable) ?? AppContext.BaseDirectory,
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        if (vulkanVisibleDeviceIndex is int vkIndex)
            startInfo.Environment["GGML_VK_VISIBLE_DEVICES"] = vkIndex.ToString(CultureInfo.InvariantCulture);

        Process process = new() { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => AppendOutputLine(e.Data);
        process.ErrorDataReceived += (_, e) => AppendOutputLine(e.Data);
        try
        {
            if (!process.Start()) { process.Dispose(); errorMessage = "Process.Start returned false for llama-server.exe."; return null; }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            DesktopWindowBridge.RegisterChildProcess(process.Id);
            return process;
        }
        catch (Exception ex) { process.Dispose(); errorMessage = $"Failed launching llama-server.exe: {ex.Message}"; return null; }
    }

    async Task<bool> WaitForHealthAsync(Process process, CancellationToken ct)
    {
        Stopwatch elapsed = Stopwatch.StartNew();
        TimeSpan deadline = TimeSpan.FromSeconds(StartupTimeoutSeconds);
        while (elapsed.Elapsed < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (process.HasExited)
            {
                Log($"[LlamaServer] Process exited early with code {process.ExitCode} after {elapsed.Elapsed.TotalSeconds:F1}s.", LogLevel.Warning, isRun: IsLogEnabled);
                return false;
            }
            if (await CheckHealthAsync(ct).ConfigureAwait(false)) return true;
            await Task.Delay(HealthPollIntervalMs, ct).ConfigureAwait(false);
        }
        Log($"[LlamaServer] Startup health wait timed out after {StartupTimeoutSeconds}s.", LogLevel.Warning, isRun: IsLogEnabled);
        return false;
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
                shouldRetry: static ex => ex is HttpRequestException, cancellationToken: ct, retryCount: 1,
                attemptTimeout: TimeSpan.FromSeconds(30), totalTimeout: TimeSpan.FromSeconds(45),
                operationName: $"LlamaSlot_{action}").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log($"[LlamaServer] Slot {action} failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); return false; }
    }

    static async Task<LlamaServerCapabilities> ProbeCapabilitiesAsync(string modelPath, string? mmprojPath, CancellationToken ct)
    {
        int totalSlots = 1;
        int ctx = Settings.LlamaContextLength.Value > 0 ? Settings.LlamaContextLength.Value : DefaultContextSize;
        string alias = Path.GetFileNameWithoutExtension(modelPath);
        string chatFormat = string.Empty;
        bool supportsTools = false, supportsParallel = false, supportsReasoning = false, supportsVision = !string.IsNullOrWhiteSpace(mmprojPath);

        JsonNode? props = await FetchJsonNodeResilientAsync("/props", ct).ConfigureAwait(false);
        if (props is JsonObject propsObj)
        {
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
                shouldRetry: static ex => ex is HttpRequestException, cancellationToken: ct, retryCount: 1,
                attemptTimeout: HealthTimeout, totalTimeout: TimeSpan.FromSeconds(12),
                operationName: $"LlamaProbe_{endpoint.TrimStart('/')}").ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { Log($"[LlamaServer] {endpoint} probe failed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); return null; }
    }

    async Task StopServerInternalAsync(CancellationToken ct)
    {
        Process? process = Interlocked.Exchange(ref _runningProcess, null);
        _activeRequestKey = null;
        CurrentCapabilities = null;
        IsHealthy = false;
        ActiveBackendSummary = string.Empty;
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
        if (LlamaServerDeviceProbe.IsValidPrimaryGgufFile(full) && seen.Add(full)) paths.Add(full);
    }

    static string? TryReadString(JsonObject node, string propertyName) =>
        node[propertyName] is JsonValue value && value.TryGetValue(out string? parsed) ? parsed : null;

    sealed record LaunchPlan(LlamaEngineCandidate Engine, string Arguments, int? VulkanVisibleDeviceIndex, string StageLabel);
}
