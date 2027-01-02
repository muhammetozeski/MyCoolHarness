using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>Describes a discovered local <c>llama-server.exe</c> binary and its classified compute backend.</summary>
/// <param name="ExecutablePath">Fully qualified path to <c>llama-server.exe</c>.</param>
/// <param name="BackendKind">Backend classification such as <c>CUDA</c>, <c>LoyalPatchedVulkan</c>, <c>Vulkan</c>, or <c>CPU</c>.</param>
/// <param name="DisplayLabel">Human-readable label identifying the backend and engine folder.</param>
public sealed record LlamaEngineCandidate(string ExecutablePath, string BackendKind, string DisplayLabel);

/// <summary>Describes a compute device reported by <c>llama-server.exe --list-devices</c>.</summary>
/// <param name="DeviceId">Device identifier such as <c>CUDA0</c> or <c>Vulkan1</c>.</param>
/// <param name="Description">Adapter description reported by the backend.</param>
/// <param name="IsCuda">True when the device belongs to a CUDA backend.</param>
/// <param name="IsDiscreteGpu">True when the adapter is classified as a discrete GPU rather than integrated or software graphics.</param>
/// <param name="VulkanIndex">Zero-based Vulkan device index, or <c>-1</c> for non-Vulkan devices.</param>
public sealed record LlamaGpuDeviceInfo(string DeviceId, string Description, bool IsCuda, bool IsDiscreteGpu, int VulkanIndex);

/// <summary>
/// Discovers local <c>llama-server.exe</c> engines across configured paths, PATH, user tool directories, and fixed drives;
/// probes compute devices via <c>--list-devices</c>; selects discrete GPUs; and validates primary GGUF files.
/// </summary>
public static class LlamaServerDeviceProbe
{
    const bool IsLogEnabled = true;
    const string ExecutableFileName = "llama-server.exe";
    const string MmprojMarker = "mmproj";
    const int ProbeTimeoutMs = 5000;

    /// <summary>Backend identifier for NVIDIA CUDA builds.</summary>
    public const string BackendCuda = "CUDA";

    /// <summary>Backend identifier for LoyalPatched Vulkan builds.</summary>
    public const string BackendLoyalPatchedVulkan = "LoyalPatchedVulkan";

    /// <summary>Backend identifier for standard Vulkan builds.</summary>
    public const string BackendVulkan = "Vulkan";

    /// <summary>Backend identifier for CPU-only builds.</summary>
    public const string BackendCpu = "CPU";

    static readonly ConcurrentDictionary<string, IReadOnlyList<LlamaGpuDeviceInfo>> DeviceCache = new(StringComparer.OrdinalIgnoreCase);
    static readonly byte[] GgufMagic = [(byte)'G', (byte)'G', (byte)'U', (byte)'F'];
    static readonly Regex DeviceLineRegex = new(
        @"^\s*(?<id>(?:CUDA|Vulkan|ROCm|HIP|SYCL|Metal|OpenCL|RPC)\d+)\s*:\s*(?<desc>.+?)(?:\s*\([^()]*\))?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    static readonly Regex MultiPartShardRegex = new(
        @"-(?<idx>\d{5})-of-(?<total>\d{5})\.gguf$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static readonly string[] IntegratedOrSoftwareMarkers =
    [
        "intel(r) uhd", "intel(r) hd", "intel(r) iris", "uhd graphics", "hd graphics",
        "iris xe", "iris plus", "microsoft basic", "llvmpipe", "swiftshader", "warp"
    ];

    static readonly string[] DiscreteGpuMarkers =
    [
        "nvidia", "geforce", "rtx", "gtx", "quadro", "tesla", "radeon rx", "radeon pro", "arc a", "arc b"
    ];

    /// <summary>Discovers existing <c>llama-server.exe</c> binaries ordered by backend preference for <paramref name="modelPath"/>.</summary>
    /// <param name="modelPath">Optional target GGUF model path; filenames containing <c>loyal</c> prioritize <c>LoyalPatchedVulkan</c>.</param>
    /// <returns>Deduplicated list of discovered engine candidates ordered from highest to lowest priority.</returns>
    public static IReadOnlyList<LlamaEngineCandidate> DiscoverEngines(string? modelPath = null)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<LlamaEngineCandidate> candidates = [];

        TryAddEngineFile(Settings.LlamaServerExecutablePath.Value, seen, candidates);
        TryAddEngineFile(TryDetectExecutableInPath(), seen, candidates);

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
            ScanSubdirectoryEngines(Path.Combine(userProfile, ".lmstudio", "extensions", "backends"), seen, candidates);

        foreach (DriveInfo drive in SafeGetFixedDrives())
        {
            string root = drive.RootDirectory.FullName;
            ScanSubdirectoryEngines(Path.Combine(root, "Datalar", ".lmstudio", "extensions", "backends"), seen, candidates);
            TryAddEngineFile(Path.Combine(root, "E", "kp", "Textgen", "app", "portable_env", "Lib", "site-packages", "llama_cpp_binaries", "bin", ExecutableFileName), seen, candidates);
            ScanSubdirectoryEngines(Path.Combine(root, "E", "kp", "Textgen", "user_data", "engines"), seen, candidates);
            ScanSubdirectoryEngines(Path.Combine(root, "KP", "PortableLocalStudio", "app", "llm-backend", "win"), seen, candidates);
        }

        bool preferLoyal = !string.IsNullOrWhiteSpace(modelPath) &&
            Path.GetFileName(modelPath).Contains("loyal", StringComparison.OrdinalIgnoreCase);

        return [.. candidates
            .OrderBy(candidate => GetBackendPriority(candidate.BackendKind, preferLoyal))
            .ThenBy(static candidate => candidate.ExecutablePath, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>Creates a classified <see cref="LlamaEngineCandidate"/> descriptor for an existing <c>llama-server.exe</c> path.</summary>
    /// <param name="executablePath">Fully qualified path to <c>llama-server.exe</c>.</param>
    /// <returns>Classified engine descriptor.</returns>
    public static LlamaEngineCandidate ClassifyEngine(string executablePath)
    {
        string fullPath = Path.GetFullPath(executablePath);
        string backend = ClassifyBackend(fullPath);
        string parentName = Path.GetFileName(Path.GetDirectoryName(fullPath) ?? string.Empty);
        string label = string.IsNullOrWhiteSpace(parentName) ? backend : $"{backend} ({parentName})";
        return new LlamaEngineCandidate(fullPath, backend, label);
    }

    /// <summary>Runs <c>llama-server.exe --list-devices</c> with a 5-second timeout and caches the parsed GPU descriptors per executable path.</summary>
    /// <param name="executablePath">Fully qualified path to <c>llama-server.exe</c>.</param>
    /// <returns>Parsed list of compute devices reported by the executable, or an empty list on failure.</returns>
    public static IReadOnlyList<LlamaGpuDeviceInfo> ProbeDevices(string executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !Path.IsPathFullyQualified(executablePath)) return [];
        string fullPath;
        try { fullPath = Path.GetFullPath(executablePath); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return []; }
        if (!File.Exists(fullPath)) return [];

        if (DeviceCache.TryGetValue(fullPath, out IReadOnlyList<LlamaGpuDeviceInfo>? cached)) return cached;

        IReadOnlyList<LlamaGpuDeviceInfo> probed = RunDeviceProbeProcess(fullPath);
        DeviceCache[fullPath] = probed;
        return probed;
    }

    /// <summary>Selects the preferred compute device from <paramref name="devices"/>, prioritizing discrete CUDA then discrete Vulkan GPUs over integrated graphics.</summary>
    /// <param name="devices">Device list returned by <see cref="ProbeDevices"/>.</param>
    /// <returns>Preferred device info, or null when <paramref name="devices"/> is empty.</returns>
    public static LlamaGpuDeviceInfo? SelectPreferredDevice(IReadOnlyList<LlamaGpuDeviceInfo> devices)
    {
        if (devices is null || devices.Count == 0) return null;
        return devices.FirstOrDefault(static d => d.IsCuda && d.IsDiscreteGpu)
            ?? devices.FirstOrDefault(static d => d.IsDiscreteGpu)
            ?? devices[0];
    }

    /// <summary>Validates that <paramref name="filePath"/> is a non-mmproj, primary (non-secondary shard) file starting with the 4-byte <c>GGUF</c> magic header.</summary>
    /// <param name="filePath">Candidate GGUF file path.</param>
    /// <returns>True when the file is a valid primary GGUF model file.</returns>
    public static bool IsValidPrimaryGgufFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !Path.IsPathFullyQualified(filePath)) return false;
        string fileName = Path.GetFileName(filePath);
        if (fileName.Contains(MmprojMarker, StringComparison.OrdinalIgnoreCase)) return false;

        Match shardMatch = MultiPartShardRegex.Match(fileName);
        if (shardMatch.Success &&
            int.TryParse(shardMatch.Groups["idx"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int shardIndex) &&
            shardIndex > 1)
        {
            return false;
        }

        try
        {
            FileInfo info = new(filePath);
            if (!info.Exists || info.Length < GgufMagic.Length) return false;
            Span<byte> header = stackalloc byte[4];
            using FileStream stream = new(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            int read = stream.Read(header);
            return read == GgufMagic.Length && header.SequenceEqual(GgufMagic);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Resolves the preferred Vulkan device index for a non-CUDA, non-CPU engine so <c>GGML_VK_VISIBLE_DEVICES</c> can isolate discrete GPUs.</summary>
    /// <param name="engine">Candidate engine descriptor.</param>
    /// <returns>Zero-based Vulkan device index, or null for CUDA/CPU or when no Vulkan device is reported.</returns>
    internal static int? ResolveVulkanDeviceIndex(LlamaEngineCandidate engine)
    {
        if (string.Equals(engine.BackendKind, BackendCuda, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(engine.BackendKind, BackendCpu, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        IReadOnlyList<LlamaGpuDeviceInfo> devices = ProbeDevices(engine.ExecutablePath);
        LlamaGpuDeviceInfo? preferred = SelectPreferredDevice(devices);
        return preferred is { IsCuda: false, VulkanIndex: >= 0 } ? preferred.VulkanIndex : null;
    }

    /// <summary>Searches fully qualified <c>PATH</c> directories for <c>llama-server.exe</c>.</summary>
    /// <returns>Full path to the executable when found; otherwise null.</returns>
    internal static string? TryDetectExecutableInPath()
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
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return null;
    }

    /// <summary>Resolves a matching <c>*mmproj*.gguf</c> file from an explicit override or sibling directory next to <paramref name="modelPath"/>.</summary>
    /// <param name="modelPath">Fully qualified GGUF model file path.</param>
    /// <param name="configuredMmprojPath">Optional explicit projector path override.</param>
    /// <param name="errorMessage">Optional I/O error message if directory scanning fails.</param>
    /// <returns>Full path to the best matching projector file, or null.</returns>
    internal static string? ResolveMmprojPathInternal(string modelPath, string? configuredMmprojPath, out string? errorMessage)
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
            Log($"[LlamaProbe] {errorMessage}", LogLevel.Warning, isRun: IsLogEnabled);
            return null;
        }
        if (candidates.Length == 0) return null;
        HashSet<string> modelTokens = TokenizeStem(Path.GetFileNameWithoutExtension(modelPath));
        return Path.GetFullPath(candidates
            .OrderByDescending(file => CountSharedTokens(modelTokens, Path.GetFileNameWithoutExtension(file)))
            .ThenBy(static file => Path.GetFileName(file), StringComparer.OrdinalIgnoreCase)
            .First());
    }

    /// <summary>Validates that <paramref name="rawPath"/> is fully qualified and exists on disk as a file or directory.</summary>
    /// <param name="rawPath">Input path string.</param>
    /// <param name="isDirectory">True to check for an existing directory; false for an existing file.</param>
    /// <param name="fullPath">Normalized full path on success; empty string otherwise.</param>
    /// <returns>True when the path is valid and exists.</returns>
    internal static bool TryGetQualifiedExistingPath(string? rawPath, bool isDirectory, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath)) return false;
        string trimmed = rawPath.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(trimmed)) return false;
        try
        {
            string candidate = Path.GetFullPath(trimmed);
            if (!(isDirectory ? Directory.Exists(candidate) : File.Exists(candidate))) return false;
            fullPath = candidate;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Log($"[LlamaProbe] Invalid {(isDirectory ? "directory" : "file")} path '{trimmed}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return false;
        }
    }

    static HashSet<string> TokenizeStem(string stem) =>
        [.. stem.ToLowerInvariant().Split(['-', '_', '.', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    static int CountSharedTokens(HashSet<string> modelTokens, string mmprojStem) =>
        TokenizeStem(mmprojStem).Count(token => token != MmprojMarker && modelTokens.Contains(token));

    static IReadOnlyList<LlamaGpuDeviceInfo> RunDeviceProbeProcess(string executablePath)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = executablePath,
            Arguments = "--list-devices",
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        StringBuilder combined = new();
        Lock bufferLock = new();
        using Process process = new() { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (bufferLock) combined.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (bufferLock) combined.AppendLine(e.Data); };

        try
        {
            if (!process.Start()) return [];
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            if (!process.WaitForExit(ProbeTimeoutMs))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                Log($"[LlamaProbe] --list-devices timed out after {ProbeTimeoutMs}ms for '{executablePath}'.", LogLevel.Warning, isRun: IsLogEnabled);
                return [];
            }

            process.WaitForExit();
            string output;
            lock (bufferLock) output = combined.ToString();
            return ParseDeviceOutput(output);
        }
        catch (Exception ex)
        {
            Log($"[LlamaProbe] --list-devices failed for '{executablePath}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return [];
        }
    }

    static IReadOnlyList<LlamaGpuDeviceInfo> ParseDeviceOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output)) return [];
        List<LlamaGpuDeviceInfo> devices = [];
        foreach (string rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            Match match = DeviceLineRegex.Match(rawLine);
            if (!match.Success) continue;

            string deviceId = match.Groups["id"].Value.Trim();
            string description = match.Groups["desc"].Value.Trim();
            bool isCuda = deviceId.StartsWith("CUDA", StringComparison.OrdinalIgnoreCase);
            int vulkanIndex = ParseVulkanIndex(deviceId);
            bool isDiscrete = ClassifyDiscreteGpu(isCuda, description);
            devices.Add(new LlamaGpuDeviceInfo(deviceId, description, isCuda, isDiscrete, vulkanIndex));
        }

        return devices;
    }

    static int ParseVulkanIndex(string deviceId)
    {
        if (!deviceId.StartsWith("Vulkan", StringComparison.OrdinalIgnoreCase)) return -1;
        return int.TryParse(deviceId[6..], NumberStyles.None, CultureInfo.InvariantCulture, out int idx) ? idx : -1;
    }

    static bool ClassifyDiscreteGpu(bool isCuda, string description)
    {
        if (isCuda) return true;
        string lower = description.ToLowerInvariant();
        foreach (string marker in IntegratedOrSoftwareMarkers)
            if (lower.Contains(marker, StringComparison.Ordinal)) return false;
        foreach (string marker in DiscreteGpuMarkers)
            if (lower.Contains(marker, StringComparison.Ordinal)) return true;
        return false;
    }

    static string ClassifyBackend(string executablePath)
    {
        if (executablePath.Contains("LoyalPatched", StringComparison.OrdinalIgnoreCase)) return BackendLoyalPatchedVulkan;
        string? directory = Path.GetDirectoryName(executablePath);
        if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
        {
            if (File.Exists(Path.Combine(directory, "ggml-cuda.dll")) || HasMatchingFile(directory, "cublas64_*.dll") ||
                executablePath.Contains("cuda", StringComparison.OrdinalIgnoreCase))
            {
                return BackendCuda;
            }

            if (File.Exists(Path.Combine(directory, "ggml-vulkan.dll")) ||
                executablePath.Contains("vulkan", StringComparison.OrdinalIgnoreCase))
            {
                return BackendVulkan;
            }
        }

        IReadOnlyList<LlamaGpuDeviceInfo> devices = ProbeDevices(executablePath);
        if (devices.Any(static d => d.IsCuda)) return BackendCuda;
        if (devices.Any(static d => d.VulkanIndex >= 0)) return BackendVulkan;
        return BackendCpu;
    }

    static bool HasMatchingFile(string directory, string searchPattern)
    {
        try { return Directory.EnumerateFiles(directory, searchPattern, SearchOption.TopDirectoryOnly).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static void ScanSubdirectoryEngines(string parentDirectory, HashSet<string> seen, List<LlamaEngineCandidate> candidates)
    {
        if (!Directory.Exists(parentDirectory)) return;
        try
        {
            foreach (string subDir in Directory.EnumerateDirectories(parentDirectory))
                TryAddEngineFile(Path.Combine(subDir, ExecutableFileName), seen, candidates);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"[LlamaProbe] Failed scanning engine folder '{parentDirectory}': {ex.Message}", LogLevel.Debug, isRun: IsLogEnabled);
        }
    }

    static void TryAddEngineFile(string? rawPath, HashSet<string> seen, List<LlamaEngineCandidate> candidates)
    {
        if (string.IsNullOrWhiteSpace(rawPath)) return;
        string trimmed = rawPath.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(trimmed)) return;
        try
        {
            string fullPath = Path.GetFullPath(trimmed);
            if (!File.Exists(fullPath) || !seen.Add(fullPath)) return;
            candidates.Add(ClassifyEngine(fullPath));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Ignore malformed candidate paths.
        }
    }

    static IReadOnlyList<DriveInfo> SafeGetFixedDrives()
    {
        List<DriveInfo> drives = [];
        try
        {
            foreach (DriveInfo drive in DriveInfo.GetDrives())
                if (drive.DriveType == DriveType.Fixed && drive.IsReady) drives.Add(drive);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"[LlamaProbe] Failed enumerating fixed drives: {ex.Message}", LogLevel.Debug, isRun: IsLogEnabled);
        }

        return drives;
    }

    static int GetBackendPriority(string backendKind, bool preferLoyal) => preferLoyal
        ? backendKind switch
        {
            BackendLoyalPatchedVulkan => 0,
            BackendCuda => 1,
            BackendVulkan => 2,
            BackendCpu => 3,
            _ => 4
        }
        : backendKind switch
        {
            BackendCuda => 0,
            BackendVulkan => 1,
            BackendLoyalPatchedVulkan => 2,
            BackendCpu => 3,
            _ => 4
        };
}
