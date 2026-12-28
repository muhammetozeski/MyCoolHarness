namespace MyCoolHarness.MainProject.DataModels;

/// <summary>Represents one global or workspace rule file discovered by the rule catalog.</summary>
/// <param name="FullPath">Absolute path to the rule file.</param>
/// <param name="DisplayName">Short label presented in the rule selector.</param>
/// <param name="IsWorkspaceAuto">Whether the file was discovered automatically inside the active workspace.</param>
/// <param name="IsEnabled">Whether this rule is currently included in compiled system prompts.</param>
/// <param name="Exists">Whether the file exists on disk.</param>
/// <param name="CharCount">Character length of <paramref name="Content"/>.</param>
/// <param name="EstimatedTokens">Approximate token budget consumed by this rule.</param>
/// <param name="Content">Raw text loaded from the rule file.</param>
public sealed record RuleFileEntry(
    string FullPath,
    string DisplayName,
    bool IsWorkspaceAuto,
    bool IsEnabled,
    bool Exists,
    int CharCount,
    int EstimatedTokens,
    string Content);

/// <summary>Captures the resolved set of rule files and token totals for a workspace.</summary>
/// <param name="WorkingDirectory">Workspace root used during discovery.</param>
/// <param name="Entries">All discovered rule file entries.</param>
/// <param name="ActiveEnabledCount">Number of existing enabled rule entries.</param>
/// <param name="TotalEstimatedTokens">Sum of estimated tokens across active enabled rules.</param>
public sealed record RuleCatalogSnapshot(
    string WorkingDirectory,
    IReadOnlyList<RuleFileEntry> Entries,
    int ActiveEnabledCount,
    int TotalEstimatedTokens);

/// <summary>Describes a discovered agent skill loaded from a skill directory.</summary>
/// <param name="Id">Stable skill identifier.</param>
/// <param name="Name">Skill display name.</param>
/// <param name="Description">Trigger and capability description from skill metadata.</param>
/// <param name="FullPath">Absolute path to the skill markdown file.</param>
/// <param name="SourceDirectory">Parent root directory scanned for this skill.</param>
/// <param name="IsFolderBased">Whether the skill resides inside its own subfolder with <c>SKILL.md</c>.</param>
/// <param name="IsExcluded">Whether the user excluded this skill from system prompts.</param>
/// <param name="IsWorkspaceLocal">Whether the skill belongs to the active workspace rather than global roots.</param>
/// <param name="Content">Full markdown content of the skill instructions.</param>
public sealed record SkillEntry(
    string Id,
    string Name,
    string Description,
    string FullPath,
    string SourceDirectory,
    bool IsFolderBased,
    bool IsExcluded,
    bool IsWorkspaceLocal,
    string Content);

/// <summary>Summarizes all discovered skills alongside active and excluded counts.</summary>
/// <param name="AllSkills">Every skill discovered across configured directories.</param>
/// <param name="ActiveSkills">Skills eligible for injection into compiled prompts.</param>
/// <param name="ExcludedCount">Number of skills excluded by user preference.</param>
/// <param name="SourceDirectories">Skill root directories scanned to produce this snapshot.</param>
public sealed record SkillCatalogSnapshot(
    IReadOnlyList<SkillEntry> AllSkills,
    IReadOnlyList<SkillEntry> ActiveSkills,
    int ExcludedCount,
    IReadOnlyList<string> SourceDirectories);

/// <summary>Reports size and preview metadata for one named section of a compiled system prompt.</summary>
/// <param name="Name">Section heading label.</param>
/// <param name="CharCount">Character count contributed by this section.</param>
/// <param name="EstimatedTokens">Approximate token count contributed by this section.</param>
/// <param name="Preview">Short leading excerpt for diagnostic inspection.</param>
public sealed record SystemPromptSection(
    string Name,
    int CharCount,
    int EstimatedTokens,
    string Preview);

/// <summary>Aggregates all inputs required to compile a deterministic system prompt.</summary>
/// <param name="WorkingDirectory">Active workspace root directory.</param>
/// <param name="RulesSnapshot">Discovered and toggled rule files.</param>
/// <param name="ActiveSkills">Catalog of non-excluded skills available for listing.</param>
/// <param name="InvokedSkills">Skills explicitly invoked for full-body inclusion.</param>
/// <param name="CustomSystemPrompt">User-configured custom instruction block.</param>
/// <param name="AdditionalProviderRule">Optional provider-specific constraint appended to the prompt.</param>
/// <param name="EnvironmentSummary">Optional host environment description.</param>
public sealed record SystemPromptInput(
    string WorkingDirectory,
    RuleCatalogSnapshot RulesSnapshot,
    IReadOnlyList<SkillEntry> ActiveSkills,
    IReadOnlyList<SkillEntry> InvokedSkills,
    string CustomSystemPrompt,
    string AdditionalProviderRule = "",
    string EnvironmentSummary = "");

/// <summary>Contains the final assembled system prompt text and section-by-section token accounting.</summary>
/// <param name="FullText">Concatenated system prompt sent to the LLM provider.</param>
/// <param name="TotalChars">Total character length of <paramref name="FullText"/>.</param>
/// <param name="EstimatedTokens">Estimated token count of <paramref name="FullText"/>.</param>
/// <param name="Sections">Per-section size and preview breakdown.</param>
public sealed record CompiledSystemPrompt(
    string FullText,
    int TotalChars,
    int EstimatedTokens,
    IReadOnlyList<SystemPromptSection> Sections);

/// <summary>Holds detected MIME metadata and normalized bytes produced when inspecting an attachment.</summary>
/// <param name="MimeType">Canonical MIME media type.</param>
/// <param name="IsVisualImage">Whether the payload represents a supported image format.</param>
/// <param name="NormalizedBytes">Original or transcoded attachment bytes ready for storage or upload.</param>
/// <param name="NormalizedFileName">File name aligned with <paramref name="MimeType"/>.</param>
/// <param name="Width">Detected image width in pixels, or zero for non-images.</param>
/// <param name="Height">Detected image height in pixels, or zero for non-images.</param>
public sealed record AttachmentMimeResult(
    string MimeType,
    bool IsVisualImage,
    byte[] NormalizedBytes,
    string NormalizedFileName,
    int Width,
    int Height);
