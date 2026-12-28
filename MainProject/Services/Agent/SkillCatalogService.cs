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
    const int MaxCollisionAttempts = 1000;

    /// <summary>Shared process-wide skill catalog service instance.</summary>
    public static readonly SkillCatalogService Shared = new();

    static readonly IReadOnlyList<string> EmptyWarnings = [];

    IReadOnlyList<string> _lastWarnings = EmptyWarnings;

    /// <summary>Gets missing-file, directory-scan, and read-error warnings collected during the most recent snapshot build.</summary>
    public IReadOnlyList<string> LastWarnings => Volatile.Read(ref _lastWarnings);

    [GeneratedRegex(@"(?<!\S)[/$]([\p{L}\p{N}_\-\.]+)", RegexOptions.CultureInvariant)]
    private static partial Regex SkillInvocationRegex();

    /// <summary>Resolves a skill path to a normalized fully qualified path using <paramref name="workingDirectory"/> for relative inputs.</summary>
    /// <param name="rawPath">Candidate absolute or relative skill file or directory path.</param>
    /// <param name="workingDirectory">Explicit base directory used only when <paramref name="rawPath"/> is relative; never falls back to <c>Environment.CurrentDirectory</c>.</param>
    /// <returns>Normalized absolute path without a trailing separator, or an empty string when invalid or relative without a valid base directory.</returns>
    public static string ResolveSkillPath(string? rawPath, string? workingDirectory = null) =>
        RuleCatalogService.ResolveRulePath(rawPath, workingDirectory);

    /// <summary>Scans all configured skill directories and direct skill files and applies <see cref="Settings.ExcludedSkillPaths"/>.</summary>
    /// <param name="workingDirectory">Active workspace root used to locate an optional <c>.skills</c> folder and resolve relative skill paths.</param>
    /// <returns>Complete skill snapshot containing all discovered skills, active subset, excluded count, and scanned roots.</returns>
    public SkillCatalogSnapshot BuildSnapshot(string? workingDirectory)
    {
        string normalizedWorkingDir = RuleCatalogService.NormalizePath(workingDirectory);
        ScanState state = new(
            normalizedWorkingDir,
            new HashSet<string>(RuleCatalogService.SplitPaths(Settings.ExcludedSkillPaths.Value, normalizedWorkingDir), StringComparer.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(workingDirectory) && normalizedWorkingDir.Length == 0)
            state.Warnings.Add($"Ignored invalid or relative workspace directory '{workingDirectory}'.");

        ScanRoot(AppPaths.SkillsDirectory, isWorkspaceLocal: false, state);
        if (normalizedWorkingDir.Length > 0)
        {
            string workspaceSkillsDir = Path.Combine(normalizedWorkingDir, WorkspaceSkillsFolderName);
            if (Directory.Exists(workspaceSkillsDir)) ScanRoot(workspaceSkillsDir, isWorkspaceLocal: true, state);
        }

        foreach (string configuredDir in RuleCatalogService.SplitPaths(Settings.SkillDirectories.Value, normalizedWorkingDir))
            ScanRoot(configuredDir, isWorkspaceLocal: false, state);

        LoadDirectSkillFiles(state);
        Volatile.Write(ref _lastWarnings, state.Warnings.Count == 0 ? EmptyWarnings : state.Warnings);

        List<SkillEntry> orderedAll = [.. state.Skills.OrderBy(static skill => skill.Name, StringComparer.OrdinalIgnoreCase).ThenBy(static skill => skill.FullPath, StringComparer.OrdinalIgnoreCase)];
        List<SkillEntry> activeSkills = [.. orderedAll.Where(static skill => !skill.IsExcluded)];
        return new SkillCatalogSnapshot(orderedAll, activeSkills, orderedAll.Count - activeSkills.Count, state.SourceDirectories);
    }

    /// <summary>Registers an external directory to scan for skills and persists settings.</summary>
    /// <param name="directoryPath">Directory path to scan.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void AddSkillDirectory(string? directoryPath, string? workingDirectory = null)
    {
        string normalized = ResolveSkillPath(directoryPath, workingDirectory);
        if (normalized.Length > 0 && UpdatePipePathSetting(Settings.SkillDirectories, [normalized], add: true, workingDirectory: workingDirectory))
            Log($"[INFO] Added skill directory '{normalized}'.", isRun: IsLogEnabled);
    }

    /// <summary>Removes an external directory from <see cref="Settings.SkillDirectories"/> and persists settings.</summary>
    /// <param name="directoryPath">Directory path to remove.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void RemoveSkillDirectory(string? directoryPath, string? workingDirectory = null)
    {
        string normalized = ResolveSkillPath(directoryPath, workingDirectory);
        if (normalized.Length > 0 && UpdatePipePathSetting(Settings.SkillDirectories, [normalized], add: false, workingDirectory: workingDirectory))
            Log($"[INFO] Removed skill directory '{normalized}'.", isRun: IsLogEnabled);
    }

    /// <summary>Adds one or more direct in-place skill file paths to <see cref="Settings.DirectSkillFilePaths"/>.</summary>
    /// <param name="files">Skill markdown or text file paths.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void AddDirectSkillFiles(IEnumerable<string> files, string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        UpdatePipePathSetting(Settings.DirectSkillFilePaths, files, add: true, workingDirectory: workingDirectory);
    }

    /// <summary>Removes a direct skill file path from <see cref="Settings.DirectSkillFilePaths"/> and <see cref="Settings.ExcludedSkillPaths"/>.</summary>
    /// <param name="fullPath">Skill file path to remove.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void RemoveDirectSkillFile(string? fullPath, string? workingDirectory = null)
    {
        string normalized = ResolveSkillPath(fullPath, workingDirectory);
        if (normalized.Length == 0) return;

        bool removedDirect = UpdatePipePathSetting(Settings.DirectSkillFilePaths, [normalized], add: false, saveNow: false, workingDirectory: workingDirectory);
        bool removedExcluded = UpdatePipePathSetting(Settings.ExcludedSkillPaths, [normalized], add: false, saveNow: false, workingDirectory: workingDirectory);
        if (removedDirect || removedExcluded) SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
    }

    /// <summary>Excludes or re-includes a single discovered skill by updating <see cref="Settings.ExcludedSkillPaths"/>.</summary>
    /// <param name="fullPath">Skill file path.</param>
    /// <param name="excluded">True to exclude this skill from prompts; false to restore it.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void SetSkillExcluded(string? fullPath, bool excluded, string? workingDirectory = null)
    {
        string normalized = ResolveSkillPath(fullPath, workingDirectory);
        if (normalized.Length > 0) UpdatePipePathSetting(Settings.ExcludedSkillPaths, [normalized], add: excluded, workingDirectory: workingDirectory);
    }

    /// <summary>Excludes or re-includes every skill located directly under <paramref name="sourceDirectory"/>.</summary>
    /// <param name="sourceDirectory">Root skill directory whose discovered skills should be updated.</param>
    /// <param name="excluded">True to exclude all skills in the directory; false to re-include them.</param>
    /// <param name="workingDirectory">Optional workspace root directory used to resolve relative paths.</param>
    public void SetDirectorySkillsExcluded(string? sourceDirectory, bool excluded, string? workingDirectory = null)
    {
        string normalizedRoot = ResolveSkillPath(sourceDirectory, workingDirectory);
        if (normalizedRoot.Length == 0 || !Directory.Exists(normalizedRoot)) return;

        List<string> targets = [.. EnumerateSkillFilesInDirectory(normalizedRoot).Select(static item => item.Path)];
        UpdatePipePathSetting(Settings.ExcludedSkillPaths, targets, add: excluded, workingDirectory: workingDirectory);
    }

    /// <summary>Creates a folder-based <c>SKILL.md</c> file under <see cref="AppPaths.SkillsDirectory"/> without overwriting existing skills.</summary>
    /// <param name="name">Human-readable skill name.</param>
    /// <param name="description">Short capability and trigger description written into YAML frontmatter.</param>
    /// <param name="bodyMarkdown">Markdown instruction body written below frontmatter.</param>
    /// <returns>The created <see cref="SkillEntry"/>.</returns>
    public SkillEntry CreateQuickSkill(string name, string description, string bodyMarkdown)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string skillsRoot = RuleCatalogService.NormalizePath(AppPaths.SkillsDirectory);
        if (skillsRoot.Length == 0) throw new InvalidOperationException("Skills directory path is invalid.");

        (string uniqueFolderName, string skillPath) = ReserveUniqueSkillPath(skillsRoot, SanitizeFolderName(name));
        string cleanName = name.Trim().Replace("\"", "\\\"");
        string cleanDescription = (description ?? string.Empty).Trim().Replace("\r", " ").Replace("\n", " ");
        string markdown = $"---\nname: {cleanName}\ndescription: {cleanDescription}\n---\n\n{(bodyMarkdown ?? string.Empty).Trim()}\n";

        using FileStream stream = new(skillPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using StreamWriter writer = new(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(markdown);

        Log($"[INFO] Created quick skill '{uniqueFolderName}' at '{skillPath}'.", isRun: IsLogEnabled);
        return new SkillEntry(uniqueFolderName, name.Trim(), cleanDescription, skillPath, skillsRoot, true, false, false, markdown);
    }

    /// <summary>Extracts active skills explicitly invoked with <c>/SkillName</c> or <c>$SkillName</c> tokens inside <paramref name="userPrompt"/>.</summary>
    /// <param name="userPrompt">User prompt text to scan for slash or dollar skill tokens.</param>
    /// <param name="activeSkills">Non-excluded skills eligible for invocation.</param>
    /// <returns>Unique invoked skills in the order they appear in <paramref name="userPrompt"/>.</returns>
    public static IReadOnlyList<SkillEntry> ExtractInvokedSkills(string? userPrompt, IReadOnlyList<SkillEntry>? activeSkills)
    {
        if (string.IsNullOrWhiteSpace(userPrompt) || activeSkills is null || activeSkills.Count == 0) return [];
        List<SkillEntry> invoked = [];
        HashSet<string> addedPaths = new(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in SkillInvocationRegex().Matches(userPrompt))
        {
            string token = match.Groups[1].Value;
            SkillEntry? matched = activeSkills.FirstOrDefault(skill => MatchesToken(skill, token));
            if (matched is not null && !string.IsNullOrWhiteSpace(matched.FullPath) && addedPaths.Add(matched.FullPath))
                invoked.Add(matched);
        }

        return invoked;
    }

    static bool UpdatePipePathSetting(Setting<string> setting, IEnumerable<string> paths, bool add, bool saveNow = true, string? workingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(paths);
        List<string> current = RuleCatalogService.SplitPaths(setting.Value, workingDirectory);
        HashSet<string> existing = new(current, StringComparer.OrdinalIgnoreCase);
        bool changed = false;

        foreach (string rawPath in paths)
        {
            if (string.IsNullOrWhiteSpace(rawPath)) continue;
            string normalized = ResolveSkillPath(rawPath, workingDirectory);
            if (normalized.Length == 0) continue;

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

        if (!changed) return false;
        setting.Value = RuleCatalogService.JoinPaths(current, workingDirectory);
        if (saveNow) SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        return true;
    }

    static void ScanRoot(string directoryPath, bool isWorkspaceLocal, ScanState state)
    {
        string normalizedRoot = ResolveSkillPath(directoryPath, state.WorkingDirectory);
        if (normalizedRoot.Length == 0 || !state.SeenRoots.Add(normalizedRoot)) return;

        state.SourceDirectories.Add(normalizedRoot);
        if (!Directory.Exists(normalizedRoot)) return;

        foreach ((string path, bool isFolderBased) in EnumerateSkillFilesInDirectory(normalizedRoot, state.Warnings))
        {
            SkillEntry? skill = LoadSkillFile(path, normalizedRoot, isFolderBased, isWorkspaceLocal, state);
            if (skill is not null && state.SeenFiles.Add(skill.FullPath)) state.Skills.Add(skill);
        }
    }

    static void LoadDirectSkillFiles(ScanState state)
    {
        foreach (string directFile in RuleCatalogService.SplitPaths(Settings.DirectSkillFilePaths.Value, state.WorkingDirectory))
        {
            if (!File.Exists(directFile))
            {
                string message = $"Missing direct skill file '{directFile}'.";
                state.Warnings.Add(message);
                Log($"[WARN] {message}", LogLevel.Warning, isRun: IsLogEnabled);
                continue;
            }

            if (!state.SeenFiles.Add(directFile)) continue;
            bool isFolderBased = string.Equals(Path.GetFileName(directFile), SkillFileName, StringComparison.OrdinalIgnoreCase);
            string sourceDir = RuleCatalogService.NormalizePath(Path.GetDirectoryName(directFile));
            SkillEntry? entry = LoadSkillFile(directFile, sourceDir, isFolderBased, isWorkspaceLocal: false, state);
            if (entry is not null) state.Skills.Add(entry);
        }
    }

    static (string FolderName, string SkillPath) ReserveUniqueSkillPath(string skillsRoot, string safeBaseName)
    {
        for (int attempt = 0; attempt <= MaxCollisionAttempts; attempt++)
        {
            string suffix = attempt == 0 ? string.Empty : $"_{attempt + 1}";
            int maxStemLength = Math.Max(1, MaxSafeFolderNameLength - suffix.Length);
            string stem = safeBaseName.Length > maxStemLength ? safeBaseName[..maxStemLength] : safeBaseName;
            string candidateFolderName = stem + suffix;
            string candidateFolder = Path.Combine(skillsRoot, candidateFolderName);
            string candidateFile = RuleCatalogService.NormalizePath(Path.Combine(candidateFolder, SkillFileName));
            if (candidateFile.Length > 0 && !File.Exists(candidateFile))
            {
                Directory.CreateDirectory(candidateFolder);
                return (candidateFolderName, candidateFile);
            }
        }

        throw new IOException($"Could not allocate a unique skill folder name for '{safeBaseName}'.");
    }

    static bool MatchesToken(SkillEntry? skill, string? token)
    {
        if (skill is null || string.IsNullOrWhiteSpace(token)) return false;
        string id = skill.Id ?? string.Empty;
        string name = skill.Name ?? string.Empty;
        return string.Equals(id, token, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, token, StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name.Replace(" ", string.Empty), token, StringComparison.OrdinalIgnoreCase);
    }

    static List<(string Path, bool IsFolderBased)> EnumerateSkillFilesInDirectory(string rootDirectory, List<string>? warnings = null)
    {
        List<(string Path, bool IsFolderBased)> files = [];
        try
        {
            foreach (string filePath in Directory.EnumerateFiles(rootDirectory))
            {
                string ext = Path.GetExtension(filePath);
                if (!ext.Equals(".md", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                string normalized = RuleCatalogService.NormalizePath(filePath);
                if (normalized.Length > 0) files.Add((normalized, false));
            }

            foreach (string subDir in Directory.EnumerateDirectories(rootDirectory))
            {
                string candidate = Path.Combine(subDir, SkillFileName);
                if (!File.Exists(candidate)) continue;
                string normalized = RuleCatalogService.NormalizePath(candidate);
                if (normalized.Length > 0) files.Add((normalized, true));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            string message = $"Could not scan skill directory '{rootDirectory}': {ex.Message}";
            warnings?.Add(message);
            Log($"[WARN] {message}", LogLevel.Warning, isRun: IsLogEnabled);
        }

        return files;
    }

    static SkillEntry? LoadSkillFile(string fullPath, string sourceDirectory, bool isFolderBased, bool isWorkspaceLocal, ScanState state)
    {
        string content;
        try
        {
            content = RuleCatalogService.ReadTextWithRetry(fullPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
        {
            string message = $"Could not read skill file '{fullPath}': {ex.Message}";
            state.Warnings.Add(message);
            Log($"[WARN] {message}", LogLevel.Warning, isRun: IsLogEnabled);
            return null;
        }

        string fallbackName = isFolderBased
            ? Path.GetFileName(Path.GetDirectoryName(fullPath) ?? fullPath)
            : Path.GetFileNameWithoutExtension(fullPath);
        (string name, string description) = ParseFrontmatter(content, fallbackName);
        return new SkillEntry(fallbackName, name, description, fullPath, sourceDirectory, isFolderBased, state.ExcludedPaths.Contains(fullPath), isWorkspaceLocal, content);
    }

    static (string Name, string Description) ParseFrontmatter(string? content, string fallbackName)
    {
        string normalized = (content ?? string.Empty).TrimStart('\uFEFF');
        string[] lines = normalized.Replace("\r\n", "\n").Split('\n');
        string parsedName = fallbackName;
        string parsedDescription = string.Empty;

        if (lines.Length >= 3 && lines[0].Trim() == "---")
        {
            int closingIndex = Array.FindIndex(lines, 1, static line => line.Trim() == "---");
            if (closingIndex > 1) (parsedName, parsedDescription) = ReadYamlFrontmatterFields(lines, closingIndex, fallbackName);
        }

        if (string.IsNullOrWhiteSpace(parsedDescription))
        {
            parsedDescription = lines.FirstOrDefault(static line =>
                !string.IsNullOrWhiteSpace(line) && line.Trim() != "---" && !line.TrimStart().StartsWith('#'))?.Trim() ?? string.Empty;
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
                    if (description.Length > 0) description.Append(' ');
                    description.Append(line.Trim());
                    continue;
                }

                inMultilineDescription = false;
            }

            if (line.StartsWith("name:", StringComparison.OrdinalIgnoreCase))
            {
                string value = StripYamlQuotes(line[5..]);
                if (value.Length > 0) name = value;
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
        return trimmed.Length >= 2 && ((trimmed[0] == '"' && trimmed[^1] == '"') || (trimmed[0] == '\'' && trimmed[^1] == '\''))
            ? trimmed[1..^1].Trim()
            : trimmed;
    }

    static string SanitizeFolderName(string name)
    {
        HashSet<char> invalidChars = [.. Path.GetInvalidFileNameChars()];
        char[] chars = name.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (invalidChars.Contains(chars[i]) || char.IsWhiteSpace(chars[i])) chars[i] = '_';

        string cleaned = new string(chars).Trim('_', '.', ' ');
        if (cleaned.Length == 0) return "Skill";
        return cleaned.Length > MaxSafeFolderNameLength ? cleaned[..MaxSafeFolderNameLength] : cleaned;
    }

    sealed class ScanState(string workingDirectory, HashSet<string> excludedPaths)
    {
        public readonly string WorkingDirectory = workingDirectory;
        public readonly HashSet<string> ExcludedPaths = excludedPaths;
        public readonly HashSet<string> SeenFiles = new(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> SeenRoots = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> SourceDirectories = [];
        public readonly List<SkillEntry> Skills = [];
        public readonly List<string> Warnings = [];
    }
}
