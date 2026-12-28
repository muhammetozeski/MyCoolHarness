using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MyCoolHarness.Verification;

/// <summary>Checks exact key and placeholder parity between <c>Strings.cs</c> and <c>lang.en.xml</c>.</summary>
static partial class LocalizationAuditor
{
    const string StringsRelativePath = "MainProject/Localization/Strings.cs";
    const string EnglishXmlRelativePath = "MainProject/Localization/lang.en.xml";

    [GeneratedRegex(@"\{\d+\}")]
    private static partial Regex PlaceholderRegex();

    /// <summary>Verifies that <c>Strings.cs</c> and <c>lang.en.xml</c> contain identical keys and format placeholders.</summary>
    /// <param name="repoRoot">Absolute path to the repository root.</param>
    /// <returns>All discovered localization parity violations.</returns>
    public static List<AuditViolation> Audit(string repoRoot)
    {
        List<AuditViolation> violations = [];
        string stringsPath = Path.Combine(repoRoot, StringsRelativePath.Replace('/', Path.DirectorySeparatorChar));
        string xmlPath = Path.Combine(repoRoot, EnglishXmlRelativePath.Replace('/', Path.DirectorySeparatorChar));

        Dictionary<string, string> codeStrings = ReadStringsCs(stringsPath, violations);
        Dictionary<string, string> xmlStrings = ReadEnglishXml(xmlPath, violations);

        foreach ((string key, string trValue) in codeStrings)
        {
            if (!xmlStrings.TryGetValue(key, out string? enValue))
            {
                violations.Add(new AuditViolation("LOC-MISSING-KEY", EnglishXmlRelativePath, 1,
                    $"Key '{key}' exists in Strings.cs but is missing from lang.en.xml."));
                continue;
            }

            string[] trPlaceholders = ExtractPlaceholders(trValue);
            string[] enPlaceholders = ExtractPlaceholders(enValue);
            if (!trPlaceholders.SequenceEqual(enPlaceholders, StringComparer.Ordinal))
            {
                violations.Add(new AuditViolation("LOC-PLACEHOLDER-MISMATCH", EnglishXmlRelativePath, 1,
                    $"Key '{key}' placeholders differ: Strings.cs=[{string.Join(",", trPlaceholders)}], lang.en.xml=[{string.Join(",", enPlaceholders)}]."));
            }
        }

        foreach (string key in xmlStrings.Keys)
        {
            if (!codeStrings.ContainsKey(key))
            {
                violations.Add(new AuditViolation("LOC-EXTRA-KEY", EnglishXmlRelativePath, 1,
                    $"Key '{key}' exists in lang.en.xml but not in Strings.cs."));
            }
        }

        return violations;
    }

    static Dictionary<string, string> ReadStringsCs(string path, List<AuditViolation> violations)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        CompilationUnitSyntax root = CSharpSyntaxTree.ParseText(File.ReadAllText(path)).GetCompilationUnitRoot();

        foreach (FieldDeclarationSyntax field in root.DescendantNodes().OfType<FieldDeclarationSyntax>())
        {
            if (!field.Modifiers.Any(SyntaxKind.PublicKeyword) || !field.Modifiers.Any(SyntaxKind.StaticKeyword)) continue;
            if (field.Declaration.Type.ToString() != "string") continue;

            foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
            {
                string key = variable.Identifier.Text;
                string value = variable.Initializer?.Value is LiteralExpressionSyntax literal
                    ? literal.Token.ValueText
                    : string.Empty;

                if (!result.TryAdd(key, value))
                {
                    violations.Add(new AuditViolation("LOC-DUPLICATE-KEY", StringsRelativePath, RoslynCodeAuditor.GetLine(variable),
                        $"Duplicate string key '{key}' in Strings.cs."));
                }
            }
        }

        return result;
    }

    static Dictionary<string, string> ReadEnglishXml(string path, List<AuditViolation> violations)
    {
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        XDocument doc = XDocument.Load(path);
        foreach (XElement element in doc.Root?.Elements("s") ?? [])
        {
            string? key = element.Attribute("name")?.Value;
            if (string.IsNullOrWhiteSpace(key))
            {
                violations.Add(new AuditViolation("LOC-INVALID-ENTRY", EnglishXmlRelativePath, 1,
                    "A <s> entry is missing its 'name' attribute."));
                continue;
            }

            if (!result.TryAdd(key, element.Value.Replace("\\n", "\n")))
            {
                violations.Add(new AuditViolation("LOC-DUPLICATE-KEY", EnglishXmlRelativePath, 1,
                    $"Duplicate key '{key}' in lang.en.xml."));
            }
        }

        return result;
    }

    static string[] ExtractPlaceholders(string text) =>
        PlaceholderRegex().Matches(text)
            .Select(static match => match.Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(static value => value, StringComparer.Ordinal)
            .ToArray();
}
