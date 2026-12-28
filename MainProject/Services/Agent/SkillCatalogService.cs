using System.Text;
using System.Text.RegularExpressions;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Scans global, workspace, and external skill roots plus direct skill files, applies per-skill exclusions, and extracts invoked skills from prompts.
/// </summary>
public sealed partial class SkillCatalogService
{
    const bool IsLogEnabled = true;
    const string SkillFileName = "SKILL.md";
    const string WorkspaceSkillsFolderName = ".skills";
    const int MaxSafeFolderNameLength = 64;

    /// <summary>Shared process-wide skill catalog service instance.</summary>
    public static readonly SkillCatalogService Shared = new();

    [GeneratedRegex(@"(?<!\S)[/$]([\p{L}\p{N}_\-\.]+)", RegexOptions.CultureInvariant)]
    private static partial Regex SkillInvocationRegex();

    /// <summary>Scans all configured skill directories and direct skill files and applies <see cref="Settings.ExcludedSkillPaths"/>.</summary>
    /// <param name="workingDirectory">Active workspace root used to locate an optional <c>.skills</c> folder.</param>
    /// <returns>Complete skill snapshot containing all discovered skills, active subset, excluded count, and scanned roots.</returns>
    public SkillCatalogSnapshot BuildSnapshot(string workingDirectory)
    {
        HashSet<string> excludedPaths = new(RuleCatalogService.SplitPaths(Settings.ExcludedSkillPaths.Value), StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenFiles = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> seenRoots = new(StringComparer.OrdinalIgnoreCase);
        List<string> sourceDirectories = [];
        List<SkillEntry> allSkills = [];

        void ScanRoot(string directoryPath, bool isWorkspaceLocal)
        {
            string normalizedRoot = RuleCatalogService.NormalizePath(directoryPath);
            if (normalizedRoot.Length == 0 || !seenRoots.Add(normalizedRoot))
            {
                return;
            }

            sourceDirectories.Add(normalizedRoot);
            if (!Directory.Exists(normalizedRoot))
            {
                return;
            }

            foreach (SkillEntry skill in ScanDirectoryEntries(normalizedRoot, isWorkspaceLocal, excludedPaths))
            {
                if (seenFiles.Add(skill.FullPath))
                {
                    allSkills.Add(skill);
                }
            }
        }

        ScanRoot(AppPaths.SkillsDirectory, isWorkspaceLocal: false);

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            string workspaceSkillsDir = Path.Combine(workingDirectory, WorkspaceSkillsFolderName);
            if (Directory.Exists(workspaceSkillsDir))
            {
                ScanRoot(workspaceSkillsDir, isWorkspaceLocal: true);
            }
        }

        foreach (string configuredDir in RuleCatalogService.SplitPaths(Settings.SkillDirectories.Value))
        {
            ScanRoot(configuredDir, isWorkspaceLocal: false);
        }

        foreach (string directFile in RuleCatalogService.SplitPaths(Settings.DirectSkillFilePaths.Value))
        {
            if (!File.Exists(directFile) || !seenFiles.Add(directFile))
            {
                continue;
            }

            bool isFolderBased = string.Equals(Path.GetFileName(directFile), SkillFileName, StringComparison.OrdinalIgnoreCase);
            string sourceDir = RuleCatalogService.NormalizePath(Path.GetDirectoryName(directFile) ?? string.Empty);
            SkillEntry? entry = LoadSkillFile(directFile, sourceDir, isFolderBased, isWorkspaceLocal: false, excludedPaths);
            if (entry is not null)
            {
                allSkills.Add(entry);
            }
        }

        List<SkillEntry> orderedAll = [.. allSkills.OrderBy(static skill => skill.Name, StringComparer.OrdinalIgnoreCase).ThenBy(static skill => skill.FullPath, StringComparer.OrdinalIgnoreCase)];
        List<SkillEntry> activeSkills = [.. orderedAll.Where(static skill => !skill.IsExcluded)];
        int excludedCount = orderedAll.Count - activeSkills.Count;
        return new SkillCatalogSnapshot(orderedAll, activeSkills, excludedCount, sourceDirectories);
    }

    /// <summary>Registers an external directory to scan for skills and persists settings.</summary>
    /// <param name="directoryPath">Directory path to scan.</param>
    public void AddSkillDirectory(string directoryPath)
    {
        if (UpdatePipePathSetting(Settings.SkillDirectories, [directoryPath], add: true))
        {
            Log($"[INFO] Added skill directory '{RuleCatalogService.NormalizePath(directoryPath)}'.", isRun: IsLogEnabled);
        }
    }

    /// <summary>Removes an external directory from <see cref="Settings.SkillDirectories"/> and persists settings.</summary>
    /// <param name="directoryPath">Directory path to remove.</param>
    public void RemoveSkillDirectory(string directoryPath)
    {
        if (UpdatePipePathSetting(Settings.SkillDirectories, [directoryPath], add: false))
        {
            Log($"[INFO] Removed skill directory '{RuleCatalogService.NormalizePath(directoryPath)}'.", isRun: IsLogEnabled);
        }
    }

    /// <summary>Adds one or more direct in-place skill file paths to <see cref="Settings.DirectSkillFilePaths"/>.</summary>
    /// <param name="files">Skill markdown or text file paths.</param>
    public void AddDirectSkillFiles(IEnumerable<string> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        UpdatePipePathSetting(Settings.DirectSkillFilePaths, files, add: true);
    }

    /// <summary>Removes a direct skill file path from <see cref="Settings.DirectSkillFilePaths"/> and <see cref="Settings.ExcludedSkillPaths"/>.</summary>
    /// <param name="fullPath">Skill file path to remove.</param>
    public void RemoveDirectSkillFile(string fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath))
        {
            return;
        }

        bool removedDirect = UpdatePipePathSetting(Settings.DirectSkillFilePaths, [fullPath], add: false, saveNow: false);
        bool removedExcluded = UpdatePipePathSetting(Settings.ExcludedSkillPaths, [fullPath], add: false, saveNow: false);
        if (removedDirect || removedExcluded)
        {
            SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        }
    }

    /// <summary>Excludes or re-includes a single discovered skill by updating <see cref="Settings.ExcludedSkillPaths"/>.</summary>
    /// <param name="fullPath">Absolute skill file path.</param>
    /// <param name="excluded">True to exclude this skill from prompts; false to restore it.</param>
    public void SetSkillExcluded(string fullPath, bool excluded) =>
        UpdatePipePathSetting(Settings.ExcludedSkillPaths, [fullPath], add: excluded);

    /// <summary>Excludes or re-includes every skill located directly under <paramref name="sourceDirectory"/>.</summary>
    /// <param name="sourceDirectory">Root skill directory whose discovered skills should be updated.</param>
    /// <param name="excluded">True to exclude all skills in the directory; false to re-include them.</param>
    public void SetDirectorySkillsExcluded(string sourceDirectory, bool excluded)
    {
        if (string.IsNullOrWhiteSpace(sourceDirectory))
        {
            return;
        }

        string normalizedRoot = RuleCatalogService.NormalizePath(sourceDirectory);
        if (!Directory.Exists(normalizedRoot))
        {
            return;
        }

        List<string> targets = [.. EnumerateSkillFilesInDirectory(normalizedRoot).Select(static item => item.Path)];
        UpdatePipePathSetting(Settings.ExcludedSkillPaths, targets, add: excluded);
    }

    static bool UpdatePipePathSetting(Setting<string> setting, IEnumerable<string> paths, bool add, bool saveNow = true)
    {
        List<string> current = RuleCatalogService.SplitPaths(setting.Value);
        HashSet<string> existing = new(current, StringComparer.OrdinalIgnoreCase);
        bool changed = false;

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            string normalized = RuleCatalogService.NormalizePath(rawPath);
            if (add && existing.Add(normalized))
            {
                current.Add(normalized);
                changed = true;
            }
            else if (!add && existing.Remove(normalized))
            {
                current.RemoveAll(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));
                changed = true;
            }
        }

        if (!changed)
        {
            return false;
        }

        setting.Value = RuleCatalogService.JoinPaths(current);
        if (saveNow)
        {
            SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        }

        return true;
    }

    /// <summary>Creates a folder-based <c>SKILL.md</c> file under <see cref="AppPaths.SkillsDirectory"/>.</summary>
    /// <param name="name">Human-readable skill name.</param>
    /// <param name="description">Short capability and trigger description written into YAML frontmatter.</param>
    /// <param name="bodyMarkdown">Markdown instruction body written below frontmatter.</param>
    /// <returns>The created <see cref="SkillEntry"/>.</returns>
    public SkillEntry CreateQuickSkill(string name, string description, string bodyMarkdown)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string safeFolderName = SanitizeFolderName(name);
        string skillFolder = Path.Combine(AppPaths.SkillsDirectory, safeFolderName);
        Directory.CreateDirectory(skillFolder);
        string skillPath = RuleCatalogService.NormalizePath(Path.Combine(skillFolder, SkillFileName));

        string cleanName = name.Trim().Replace("\"", "\\\"");
        string cleanDescription = (description ?? string.Empty).Trim().Replace("\r", " ").Replace("\n", " ");
        string markdown = $"---\nname: {cleanName}\ndescription: {cleanDescription}\n---\n\n{(bodyMarkdown ?? string.Empty).Trim()}\n";
        File.WriteAllText(skillPath, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Log($"[INFO] Created quick skill '{safeFolderName}' at '{skillPath}'.", isRun: IsLogEnabled);

        return new SkillEntry(
            Id: safeFolderName,
            Name: name.Trim(),
            Description: cleanDescription,
            FullPath: skillPath,
            SourceDirectory: RuleCatalogService.NormalizePath(AppPaths.SkillsDirectory),
            IsFolderBased: true,
            IsExcluded: false,
            IsWorkspaceLocal: false,
            Content: markdown);
    }

    /// <summary>Extracts active skills explicitly invoked with <c>/SkillName</c> or <c>$SkillName</c> tokens inside <paramref name="userPrompt"/>.</summary>
    /// <param name="userPrompt">User prompt text to scan for slash or dollar skill tokens.</param>
    /// <param name="activeSkills">Non-excluded skills eligible for invocation.</param>
    /// <returns>Unique invoked skills in the order they appear in <paramref name="userPrompt"/>.</returns>
    public static IReadOnlyList<SkillEntry> ExtractInvokedSkills(string userPrompt, IReadOnlyList<SkillEntry> activeSkills)
    {
        if (string.IsNullOrWhiteSpace(userPrompt) || activeSkills is null || activeSkills.Count == 0)
        {
            return [];
        }

        List<SkillEntry> invoked = [];
        HashSet<string> addedPaths = new(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in SkillInvocationRegex().Matches(userPrompt))
        {
            string token = match.Groups[1].Value;
            SkillEntry? matched = activeSkills.FirstOrDefault(skill => MatchesToken(skill, token));
            if (matched is not null && addedPaths.Add(matched.FullPath))
            {
                invoked.Add(matched);
            }
        }

        return invoked;
    }

    static bool MatchesToken(SkillEntry skill, string token)
    {
        if (string.Equals(skill.Id, token, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(skill.Name, token, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string compactName = skill.Name.Replace(" ", string.Empty);
        return string.Equals(compactName, token, StringComparison.OrdinalIgnoreCase);
    }

    static List<SkillEntry> ScanDirectoryEntries(string rootDirectory, bool isWorkspaceLocal, HashSet<string> excludedPaths)
    {
        List<SkillEntry> entries = [];
        foreach ((string path, bool isFolderBased) in EnumerateSkillFilesInDirectory(rootDirectory))
        {
            SkillEntry? entry = LoadSkillFile(path, rootDirectory, isFolderBased, isWorkspaceLocal, excludedPaths);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    static List<(string Path, bool IsFolderBased)> EnumerateSkillFilesInDirectory(string rootDirectory)
    {
        List<(string Path, bool IsFolderBased)> files = [];
        try
        {
            foreach (string filePath in Directory.EnumerateFiles(rootDirectory))
            {
                string ext = Path.GetExtension(filePath);
                if (ext.Equals(".md", StringComparison.OrdinalIgnoreCase) || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    files.Add((RuleCatalogService.NormalizePath(filePath), false));
                }
            }

            foreach (string subDir in Directory.EnumerateDirectories(rootDirectory))
            {
                string candidate = Path.Combine(subDir, SkillFileName);
                if (File.Exists(candidate))
                {
                    files.Add((RuleCatalogService.NormalizePath(candidate), true));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"[WARN] Could not scan skill directory '{rootDirectory}': {ex.Message}", isRun: IsLogEnabled);
        }

        return files;
    }

    static SkillEntry? LoadSkillFile(
        string fullPath,
        string sourceDirectory,
        bool isFolderBased,
        bool isWorkspaceLocal,
        HashSet<string> excludedPaths)
    {
        string content;
        try
        {
            content = File.ReadAllText(fullPath, Encoding.UTF8);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"[WARN] Could not read skill file '{fullPath}': {ex.Message}", isRun: IsLogEnabled);
            return null;
        }

        string fallbackName = isFolderBased
            ? Path.GetFileName(Path.GetDirectoryName(fullPath) ?? fullPath)
            : Path.GetFileNameWithoutExtension(fullPath);
        (string name, string description) = ParseFrontmatter(content, fallbackName);
        bool isExcluded = excludedPaths.Contains(fullPath);

        return new SkillEntry(
            Id: fallbackName,
            Name: name,
            Description: description,
            FullPath: fullPath,
            SourceDirectory: sourceDirectory,
            IsFolderBased: isFolderBased,
            IsExcluded: isExcluded,
            IsWorkspaceLocal: isWorkspaceLocal,
            Content: content);
    }

    static (string Name, string Description) ParseFrontmatter(string content, string fallbackName)
    {
        string normalized = content.TrimStart('\uFEFF');
        string[] lines = normalized.Replace("\r\n", "\n").Split('\n');
        string parsedName = fallbackName;
        string parsedDescription = string.Empty;

        if (lines.Length >= 3 && lines[0].Trim() == "---")
        {
            int closingIndex = -1;
            for (int i = 1; i < lines.Length; i++)
            {
                if (lines[i].Trim() == "---")
                {
                    closingIndex = i;
                    break;
                }
            }

            if (closingIndex > 1)
            {
                (parsedName, parsedDescription) = ReadYamlFrontmatterFields(lines, closingIndex, fallbackName);
            }
        }

        if (string.IsNullOrWhiteSpace(parsedDescription))
        {
            parsedDescription = lines.FirstOrDefault(static line =>
                !string.IsNullOrWhiteSpace(line) &&
                line.Trim() != "---" &&
                !line.TrimStart().StartsWith('#'))?.Trim() ?? string.Empty;
        }

        return (parsedName, parsedDescription);
    }

    static (string Name, string Description) ReadYamlFrontmatterFields(string[] lines, int closingIndex, string fallbackName)
    {
        string name = fallbackName;
        StringBuilder description = new();
        bool inMultilineDescription = false;

        for (int i = 1; i < closingIndex; i++)
        {
            string line = lines[i];
            if (inMultilineDescription)
            {
                if (line.Length == 0 || char.IsWhiteSpace(line[0]))
                {
                    if (description.Length > 0)
                    {
                        description.Append(' ');
                    }

                    description.Append(line.Trim());
                    continue;
                }

                inMultilineDescription = false;
            }

            if (line.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            {
                string value = StripYamlQuotes(line[5..]);
                if (value.Length > 0)
                {
                    name = value;
                }
            }
            else if (line.StartsWith("description:", StringComparison.OrdinalIgnoreCase))
            {
                string value = line[12..].Trim();
                if (value is ">" or "|" or ">-" or "|-")
                {
                    description.Clear();
                    inMultilineDescription = true;
                }
                else
                {
                    description.Clear().Append(StripYamlQuotes(value));
                }
            }
        }

        return (name, description.ToString().Trim());
    }

    static string StripYamlQuotes(string value)
    {
        string trimmed = value.Trim();
        if (trimmed.Length >= 2 &&
            ((trimmed[0] == '"' && trimmed[^1] == '"') || (trimmed[0] == '\'' && trimmed[^1] == '\'')))
        {
            return trimmed[1..^1].Trim();
        }

        return trimmed;
    }

    static string SanitizeFolderName(string name)
    {
        HashSet<char> invalidChars = [.. Path.GetInvalidFileNameChars()];
        char[] chars = name.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (invalidChars.Contains(chars[i]) || char.IsWhiteSpace(chars[i]))
            {
                chars[i] = '_';
            }
        }

        string cleaned = new string(chars).Trim('_', '.', ' ');
        if (cleaned.Length == 0)
        {
            return "Skill";
        }

        return cleaned.Length > MaxSafeFolderNameLength ? cleaned[..MaxSafeFolderNameLength] : cleaned;
    }
}
