using System.Text;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Resolves, orders, toggles, and reads multiple in-place <c>AGENTS.md</c> and custom rule files referenced by <see cref="Settings"/>.
/// </summary>
public sealed class RuleCatalogService
{
    const bool IsLogEnabled = true;
    const string WorkspaceAgentsFileName = "AGENTS.md";
    const char PathDelimiter = '|';

    /// <summary>Shared process-wide rule catalog service instance.</summary>
    public static readonly RuleCatalogService Shared = new();

    /// <summary>Builds a rule snapshot for <paramref name="workingDirectory"/> by reading the optional workspace <c>AGENTS.md</c> and all configured rule paths in place.</summary>
    /// <param name="workingDirectory">Active workspace root directory used for automatic <c>AGENTS.md</c> discovery.</param>
    /// <returns>Ordered rule entries alongside active enabled count and total estimated token budget.</returns>
    public RuleCatalogSnapshot BuildSnapshot(string workingDirectory)
    {
        List<RuleFileEntry> entries = [];
        HashSet<string> seenPaths = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> disabledPaths = new(SplitPaths(Settings.DisabledRuleFilePaths.Value), StringComparer.OrdinalIgnoreCase);

        if (Settings.AutoLoadWorkspaceAgentsMd.Value && !string.IsNullOrWhiteSpace(workingDirectory))
        {
            string workspaceAgentsPath = NormalizePath(Path.Combine(workingDirectory, WorkspaceAgentsFileName));
            if (File.Exists(workspaceAgentsPath) && seenPaths.Add(workspaceAgentsPath))
            {
                entries.Add(LoadRuleEntry(workspaceAgentsPath, isWorkspaceAuto: true, isEnabled: !disabledPaths.Contains(workspaceAgentsPath)));
            }
        }

        foreach (string rulePath in SplitPaths(Settings.RuleFilePaths.Value))
        {
            if (!seenPaths.Add(rulePath))
            {
                continue;
            }

            entries.Add(LoadRuleEntry(rulePath, isWorkspaceAuto: false, isEnabled: !disabledPaths.Contains(rulePath)));
        }

        int activeEnabledCount = entries.Count(static entry => entry.IsEnabled && entry.Exists);
        int totalEstimatedTokens = entries.Where(static entry => entry.IsEnabled && entry.Exists).Sum(static entry => entry.EstimatedTokens);
        return new RuleCatalogSnapshot(workingDirectory ?? string.Empty, entries, activeEnabledCount, totalEstimatedTokens);
    }

    /// <summary>Appends one or more unique rule file paths to <see cref="Settings.RuleFilePaths"/> and persists settings.</summary>
    /// <param name="paths">Absolute or relative rule file paths to register in place.</param>
    public void AddRuleFiles(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        List<string> current = SplitPaths(Settings.RuleFilePaths.Value);
        HashSet<string> existing = new(current, StringComparer.OrdinalIgnoreCase);
        bool changed = false;

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string normalized = NormalizePath(rawPath);
            if (existing.Add(normalized))
            {
                current.Add(normalized);
                changed = true;
            }
        }

        if (!changed)
        {
            return;
        }

        Settings.RuleFilePaths.Value = JoinPaths(current);
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        Log($"[INFO] Updated RuleFilePaths ({current.Count} configured).", isRun: IsLogEnabled);
    }

    /// <summary>Removes a configured rule file path from <see cref="Settings.RuleFilePaths"/> and <see cref="Settings.DisabledRuleFilePaths"/>.</summary>
    /// <param name="fullPath">Rule file path to remove.</param>
    public void RemoveRuleFile(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        string normalized = NormalizePath(fullPath);
        List<string> configured = SplitPaths(Settings.RuleFilePaths.Value);
        int removedConfigured = configured.RemoveAll(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));

        List<string> disabled = SplitPaths(Settings.DisabledRuleFilePaths.Value);
        int removedDisabled = disabled.RemoveAll(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));

        if (removedConfigured == 0 && removedDisabled == 0)
        {
            return;
        }

        Settings.RuleFilePaths.Value = JoinPaths(configured);
        Settings.DisabledRuleFilePaths.Value = JoinPaths(disabled);
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        Log($"[INFO] Removed rule path '{normalized}'.", isRun: IsLogEnabled);
    }

    /// <summary>Shifts a configured rule file's priority order within <see cref="Settings.RuleFilePaths"/> by <paramref name="delta"/> positions.</summary>
    /// <param name="fullPath">Rule file path to reorder.</param>
    /// <param name="delta">Relative index offset (negative moves earlier, positive moves later).</param>
    public void MoveRuleFile(string fullPath, int delta)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || delta == 0)
        {
            return;
        }

        string normalized = NormalizePath(fullPath);
        List<string> configured = SplitPaths(Settings.RuleFilePaths.Value);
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

        Settings.RuleFilePaths.Value = JoinPaths(configured);
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    /// <summary>Enables or disables a rule file by updating <see cref="Settings.DisabledRuleFilePaths"/> and saving settings.</summary>
    /// <param name="fullPath">Target rule file path.</param>
    /// <param name="enabled">True to include the rule in prompts; false to disable it.</param>
    public void SetRuleEnabled(string fullPath, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        string normalized = NormalizePath(fullPath);
        List<string> disabled = SplitPaths(Settings.DisabledRuleFilePaths.Value);
        bool currentlyDisabled = disabled.Any(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));

        if (enabled && !currentlyDisabled)
        {
            return;
        }

        if (!enabled && currentlyDisabled)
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

        Settings.DisabledRuleFilePaths.Value = JoinPaths(disabled);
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

    static RuleFileEntry LoadRuleEntry(string fullPath, bool isWorkspaceAuto, bool isEnabled)
    {
        string displayName = BuildDisplayName(fullPath);
        bool exists = File.Exists(fullPath);
        string content = string.Empty;

        if (exists)
        {
            try
            {
                content = File.ReadAllText(fullPath, Encoding.UTF8);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Log($"[WARN] Could not read rule file '{fullPath}': {ex.Message}", isRun: IsLogEnabled);
                exists = false;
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

    internal static List<string> SplitPaths(string raw)
    {
        List<string> result = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string token in raw.Split(PathDelimiter, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string normalized = NormalizePath(token);
            if (normalized.Length > 0 && seen.Add(normalized))
            {
                result.Add(normalized);
            }
        }

        return result;
    }

    internal static string JoinPaths(IEnumerable<string> paths)
    {
        List<string> ordered = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string normalized = NormalizePath(path);
            if (seen.Add(normalized))
            {
                ordered.Add(normalized);
            }
        }

        return string.Join(PathDelimiter, ordered);
    }

    internal static string NormalizePath(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return trimmed;
        }
    }
}
