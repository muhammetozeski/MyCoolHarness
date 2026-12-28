using System.Text;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Pure compiler that assembles workspace context, enabled <c>AGENTS.md</c> files, active skill index, and invoked skill bodies into a deterministic system prompt.
/// </summary>
public static class SystemPromptBuilder
{
    const int PreviewMaxChars = 160;
    const string SectionSeparator = "\n\n";

    /// <summary>Compiles <paramref name="input"/> without reading disk or mutating global settings, returning both assembled text and per-section token estimates.</summary>
    /// <param name="input">Immutable prompt compilation inputs.</param>
    /// <returns>Compiled prompt text, total character/token counts, and section breakdown.</returns>
    public static CompiledSystemPrompt Compile(SystemPromptInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        List<(string Name, string Body)> rawSections = [];

        AddEnvironmentSection(rawSections, input.WorkingDirectory, input.EnvironmentSummary);

        if (!string.IsNullOrWhiteSpace(input.CustomSystemPrompt))
        {
            rawSections.Add(("Custom System Prompt", $"### Custom Instructions\n\n{input.CustomSystemPrompt.Trim()}"));
        }

        if (!string.IsNullOrWhiteSpace(input.AdditionalProviderRule))
        {
            rawSections.Add(("Provider Rules", $"### Provider Rules\n\n{input.AdditionalProviderRule.Trim()}"));
        }

        AddRuleSections(rawSections, input.RulesSnapshot);
        AddActiveSkillsIndexSection(rawSections, input.ActiveSkills);
        AddInvokedSkillSections(rawSections, input.InvokedSkills);

        List<SystemPromptSection> sectionSummaries = [];
        StringBuilder fullBuilder = new();

        for (int i = 0; i < rawSections.Count; i++)
        {
            (string name, string body) = rawSections[i];
            if (i > 0)
            {
                fullBuilder.Append(SectionSeparator);
            }

            fullBuilder.Append(body);
            sectionSummaries.Add(new SystemPromptSection(name, body.Length, EstimateTokens(body.Length), BuildPreview(body)));
        }

        string fullText = fullBuilder.ToString();
        return new CompiledSystemPrompt(fullText, fullText.Length, EstimateTokens(fullText.Length), sectionSummaries);
    }

    static void AddEnvironmentSection(List<(string Name, string Body)> sections, string workingDirectory, string environmentSummary)
    {
        StringBuilder builder = new();
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            builder.Append("Active Working Directory: ").Append(workingDirectory.Trim());
        }

        if (!string.IsNullOrWhiteSpace(environmentSummary))
        {
            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(environmentSummary.Trim());
        }

        if (builder.Length > 0)
        {
            sections.Add(("Workspace & Environment", $"### Workspace & Environment\n\n{builder}"));
        }
    }

    static void AddRuleSections(List<(string Name, string Body)> sections, RuleCatalogSnapshot? rulesSnapshot)
    {
        if (rulesSnapshot?.Entries is null)
        {
            return;
        }

        foreach (RuleFileEntry entry in rulesSnapshot.Entries)
        {
            if (!entry.IsEnabled || !entry.Exists || string.IsNullOrWhiteSpace(entry.Content))
            {
                continue;
            }

            string body = $"### AGENTS.md: {entry.DisplayName} ({entry.FullPath})\n\n{entry.Content.Trim()}";
            sections.Add(($"AGENTS.md: {entry.DisplayName}", body));
        }
    }

    static void AddActiveSkillsIndexSection(List<(string Name, string Body)> sections, IReadOnlyList<SkillEntry>? activeSkills)
    {
        if (activeSkills is null || activeSkills.Count == 0)
        {
            return;
        }

        StringBuilder builder = new("### Active Skills Index\n\nInvoke any skill below with /Name or $Name.\n");
        foreach (SkillEntry skill in activeSkills)
        {
            string description = string.IsNullOrWhiteSpace(skill.Description) ? "No description." : skill.Description.Trim();
            builder.Append("- ").Append(skill.Name).Append(": ").Append(description).Append(" [").Append(skill.FullPath).Append("]\n");
        }

        sections.Add(("Active Skills Index", builder.ToString().TrimEnd()));
    }

    static void AddInvokedSkillSections(List<(string Name, string Body)> sections, IReadOnlyList<SkillEntry>? invokedSkills)
    {
        if (invokedSkills is null || invokedSkills.Count == 0)
        {
            return;
        }

        HashSet<string> includedPaths = new(StringComparer.OrdinalIgnoreCase);
        foreach (SkillEntry skill in invokedSkills)
        {
            if (string.IsNullOrWhiteSpace(skill.Content) || !includedPaths.Add(skill.FullPath))
            {
                continue;
            }

            string body = $"### Invoked Skill: {skill.Name} ({skill.FullPath})\n\n{skill.Content.Trim()}";
            sections.Add(($"Invoked Skill: {skill.Name}", body));
        }
    }

    static string BuildPreview(string body)
    {
        string flattened = body.Replace("\r", " ").Replace("\n", " ").Trim();
        return flattened.Length <= PreviewMaxChars ? flattened : flattened[..PreviewMaxChars] + "...";
    }

    static int EstimateTokens(int charCount) => (charCount + 3) / 4;
}
