using System.Text;
using MyCoolHarness.MainProject.DataModels;
using Polly;
using Polly.Retry;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Resolves, orders, toggles, and reads multiple in-place <c>AGENTS.md</c> and custom rule files referenced by <see cref="Settings"/>.
/// </summary>
public sealed class RuleCatalogService
{
    const bool IsLogEnabled = true;
    const string WorkspaceAgentsFileName = "AGENTS.md";
    const char PathDelimiter = '|';
    const int ReadRetryCount = 2;
    const int ReadRetryDelayMs = 50;

    /// <summary>Shared process-wide rule catalog service instance.</summary>
    public static readonly RuleCatalogService Shared = new();

    static readonly ResiliencePipeline FileReadRetryPipeline = BuildFileReadRetryPipeline();
    static readonly IReadOnlyDictionary<string, string> EmptyErrors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    IReadOnlyDictionary<string, string> _lastReadErrors = EmptyErrors;

    /// <summary>Gets file path to error message mappings captured for existing rule files that failed to read during the most recent snapshot build.</summary>
    public IReadOnlyDictionary<string, string> LastReadErrors => Volatile.Read(ref _lastReadErrors);

    /// <summary>Builds a rule snapshot for <paramref name="workingDirectory"/> by reading the optional workspace <c>AGENTS.md</c> and all configured rule paths in place.</summary>
    /// <param name="workingDirectory">Active workspace root directory used for automatic <c>AGENTS.md</c> discovery and relative rule resolution.</param>
    /// <returns>Ordered rule entries alongside active enabled count and total estimated token budget.</returns>
    public RuleCatalogSnapshot BuildSnapshot(string? workingDirectory)
    {
        string normalizedWorkingDir = NormalizePath(workingDirectory);
        List<RuleFileEntry> entries = [];
        Dictionary<string, string> readErrors = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenPaths = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> disabledPaths = new(SplitPaths(Settings.DisabledRuleFilePaths.Value, normalizedWorkingDir), StringComparer.OrdinalIgnoreCase);

        if (Settings.AutoLoadWorkspaceAgentsMd.Value && normalizedWorkingDir.Length > 0)
        {
            string workspaceAgentsPath = ResolveRulePath(Path.Combine(normalizedWorkingDir, WorkspaceAgentsFileName), normalizedWorkingDir);
            if (workspaceAgentsPath.Length > 0 && File.Exists(workspaceAgentsPath) && seenPaths.Add(workspaceAgentsPath))
            {
                entries.Add(LoadRuleEntry(workspaceAgentsPath, isWorkspaceAuto: true, isEnabled: !disabledPaths.Contains(workspaceAgentsPath), readErrors));
            }
        }

        foreach (string rulePath in SplitPaths(Settings.RuleFilePaths.Value, normalizedWorkingDir))
        {
            if (!seenPaths.Add(rulePath))
            {
                continue;
            }

            entries.Add(LoadRuleEntry(rulePath, isWorkspaceAuto: false, isEnabled: !disabledPaths.Contains(rulePath), readErrors));
        }

        Volatile.Write(ref _lastReadErrors, readErrors.Count == 0 ? EmptyErrors : readErrors);

        int activeEnabledCount = entries.Count(entry => entry.IsEnabled && entry.Exists && !readErrors.ContainsKey(entry.FullPath));
        int totalEstimatedTokens = entries.Where(entry => entry.IsEnabled && entry.Exists && !readErrors.ContainsKey(entry.FullPath)).Sum(static entry => entry.EstimatedTokens);
        return new RuleCatalogSnapshot(normalizedWorkingDir, entries, activeEnabledCount, totalEstimatedTokens);
    }

    /// <summary>Appends one or more unique rule file paths to <see cref="Settings.RuleFilePaths"/> and persists settings.</summary>
    /// <param name="paths">Fully qualified rule file paths, or relative paths resolved against <paramref name="workingDirectory"/>.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths without reading <c>Environment.CurrentDirectory</c>.</param>
    public void AddRuleFiles(IEnumerable<string> paths, string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        List<string> current = SplitPaths(Settings.RuleFilePaths.Value, workingDirectory);
        HashSet<string> existing = new(current, StringComparer.OrdinalIgnoreCase);
        bool changed = false;

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string normalized = ResolveRulePath(rawPath, workingDirectory);
            if (normalized.Length > 0 && existing.Add(normalized))
            {
                current.Add(normalized);
                changed = true;
            }
        }

        if (!changed)
        {
            return;
        }

        Settings.RuleFilePaths.Value = JoinPaths(current, workingDirectory);
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        Log($"[INFO] Updated RuleFilePaths ({current.Count} configured).", isRun: IsLogEnabled);
    }

    /// <summary>Removes a configured rule file path from <see cref="Settings.RuleFilePaths"/> and <see cref="Settings.DisabledRuleFilePaths"/>.</summary>
    /// <param name="fullPath">Rule file path to remove.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void RemoveRuleFile(string? fullPath, string? workingDirectory = null)
    {
        string normalized = ResolveRulePath(fullPath, workingDirectory);
        if (normalized.Length == 0)
        {
            return;
        }

        List<string> configured = SplitPaths(Settings.RuleFilePaths.Value, workingDirectory);
        int removedConfigured = configured.RemoveAll(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));

        List<string> disabled = SplitPaths(Settings.DisabledRuleFilePaths.Value, workingDirectory);
        int removedDisabled = disabled.RemoveAll(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));

        if (removedConfigured == 0 && removedDisabled == 0)
        {
            return;
        }

        Settings.RuleFilePaths.Value = JoinPaths(configured, workingDirectory);
        Settings.DisabledRuleFilePaths.Value = JoinPaths(disabled, workingDirectory);
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        Log($"[INFO] Removed rule path '{normalized}'.", isRun: IsLogEnabled);
    }

    /// <summary>Shifts a configured rule file's priority order within <see cref="Settings.RuleFilePaths"/> by <paramref name="delta"/> positions.</summary>
    /// <param name="fullPath">Rule file path to reorder.</param>
    /// <param name="delta">Relative index offset (negative moves earlier, positive moves later).</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void MoveRuleFile(string? fullPath, int delta, string? workingDirectory = null)
    {
        if (delta == 0)
        {
            return;
        }

        string normalized = ResolveRulePath(fullPath, workingDirectory);
        if (normalized.Length == 0)
        {
            return;
        }

        List<string> configured = SplitPaths(Settings.RuleFilePaths.Value, workingDirectory);
        int index = configured.FindIndex(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            return;
        }

        int targetIndex = Math.Clamp(index + delta, 0, configured.Count - 1);
        if (targetIndex == index)
        {
            return;
        }

        string item = configured[index];
        configured.RemoveAt(index);
        configured.Insert(targetIndex, item);

        Settings.RuleFilePaths.Value = JoinPaths(configured, workingDirectory);
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    /// <summary>Enables or disables a rule file by updating <see cref="Settings.DisabledRuleFilePaths"/> and saving settings.</summary>
    /// <param name="fullPath">Target rule file path.</param>
    /// <param name="enabled">True to include the rule in prompts; false to disable it.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void SetRuleEnabled(string? fullPath, bool enabled, string? workingDirectory = null)
    {
        string normalized = ResolveRulePath(fullPath, workingDirectory);
        if (normalized.Length == 0)
        {
            return;
        }

        List<string> disabled = SplitPaths(Settings.DisabledRuleFilePaths.Value, workingDirectory);
        bool currentlyDisabled = disabled.Any(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));

        if (enabled == !currentlyDisabled)
        {
            return;
        }

        if (enabled)
        {
            disabled.RemoveAll(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            disabled.Add(normalized);
        }

        Settings.DisabledRuleFilePaths.Value = JoinPaths(disabled, workingDirectory);
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    /// <summary>Toggles automatic discovery of the active workspace <c>AGENTS.md</c> file and saves settings.</summary>
    /// <param name="enabled">True to auto-load workspace <c>AGENTS.md</c>; otherwise false.</param>
    public void SetAutoLoadWorkspaceAgentsMd(bool enabled)
    {
        if (Settings.AutoLoadWorkspaceAgentsMd.Value == enabled)
        {
            return;
        }

        Settings.AutoLoadWorkspaceAgentsMd.Value = enabled;
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    /// <summary>Resolves a rule or catalog path to a normalized fully qualified path using <paramref name="workingDirectory"/> for relative inputs.</summary>
    /// <param name="rawPath">Candidate absolute or relative filesystem path.</param>
    /// <param name="workingDirectory">Explicit base directory used only when <paramref name="rawPath"/> is relative; never falls back to <c>Environment.CurrentDirectory</c>.</param>
    /// <returns>Normalized absolute path without a trailing separator, or an empty string when invalid or relative without a valid base directory.</returns>
    public static string ResolveRulePath(string? rawPath, string? workingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
        {
            return string.Empty;
        }

        string trimmed = rawPath.Trim();
        if (Path.IsPathFullyQualified(trimmed))
        {
            return NormalizePath(trimmed);
        }

        string normalizedBase = NormalizePath(workingDirectory);
        if (normalizedBase.Length == 0)
        {
            Log($"[WARN] Rejected relative path '{trimmed}' because no fully qualified base directory was supplied.", LogLevel.Warning, isRun: IsLogEnabled);
            return string.Empty;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed, normalizedBase));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Log($"[WARN] Invalid path '{trimmed}' relative to '{normalizedBase}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return string.Empty;
        }
    }

    internal static string ReadTextWithRetry(string fullPath) =>
        FileReadRetryPipeline.Execute(static path => File.ReadAllText(path, Encoding.UTF8), fullPath);

    internal static List<string> SplitPaths(string? raw, string? baseDirectory = null)
    {
        List<string> result = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string token in raw.Split(PathDelimiter, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string normalized = ResolveRulePath(token, baseDirectory);
            if (normalized.Length > 0 && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    internal static string JoinPaths(IEnumerable<string> paths, string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        List<string> ordered = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string normalized = ResolveRulePath(path, baseDirectory);
            if (normalized.Length > 0 && seen.Add(normalized))
            {
                ordered.Add(normalized);
            }
        }

        return string.Join(PathDelimiter, ordered);
    }

    internal static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        string trimmed = path.Trim();
        if (!Path.IsPathFullyQualified(trimmed))
        {
            Log($"[WARN] Rejected non-fully-qualified path '{trimmed}'.", LogLevel.Warning, isRun: IsLogEnabled);
            return string.Empty;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            Log($"[WARN] Invalid path '{trimmed}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return string.Empty;
        }
    }

    static RuleFileEntry LoadRuleEntry(string fullPath, bool isWorkspaceAuto, bool isEnabled, Dictionary<string, string> readErrors)
    {
        string displayName = BuildDisplayName(fullPath);
        bool exists = File.Exists(fullPath);
        string content = string.Empty;

        if (exists)
        {
            try
            {
                content = ReadTextWithRetry(fullPath);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Log($"[WARN] Rule file '{fullPath}' disappeared before read completed: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
                exists = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log($"[ERROR] Could not read existing rule file '{fullPath}': {ex.Message}", LogLevel.Error, isRun: IsLogEnabled);
                readErrors[fullPath] = ex.Message;
            }
        }

        int charCount = content.Length;
        int estimatedTokens = (charCount + 3) / 4;
        return new RuleFileEntry(fullPath, displayName, isWorkspaceAuto, isEnabled, exists, charCount, estimatedTokens, content);
    }

    static string BuildDisplayName(string fullPath)
    {
        string fileName = Path.GetFileName(fullPath);
        if (!string.Equals(fileName, WorkspaceAgentsFileName, StringComparison.OrdinalIgnoreCase))
        {
            return fileName;
        }

        string? parentDir = Path.GetDirectoryName(fullPath);
        string parentName = string.IsNullOrWhiteSpace(parentDir) ? string.Empty : Path.GetFileName(parentDir);
        return string.IsNullOrWhiteSpace(parentName) ? fileName : $"{parentName}/{fileName}";
    }

    static ResiliencePipeline BuildFileReadRetryPipeline() =>
        new ResiliencePipelineBuilder()
            .AddRetry(new RetryStrategyOptions
            {
                MaxRetryAttempts = ReadRetryCount,
                Delay = TimeSpan.FromMilliseconds(ReadRetryDelayMs),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = static args => ValueTask.FromResult(
                    args.Outcome.Exception is IOException and not FileNotFoundException and not DirectoryNotFoundException)
            })
            .Build();
}
