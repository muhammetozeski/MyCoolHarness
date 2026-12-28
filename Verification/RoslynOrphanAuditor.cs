using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MyCoolHarness.Verification;

/// <summary>Detects top-level production types that are never referenced by any other production file.</summary>
static partial class RoslynOrphanAuditor
{
    static readonly HashSet<string> ExemptTypeNames = new(StringComparer.Ordinal)
    {
        "App",
        "MauiProgram",
        "MainPage",
        "Strings",
        "GlobalUsings",
        "NavigationData",
        "NavigationGenerator",
        // Phase 1 foundational contracts verified by RuntimeVerificationTests and consumed in subsequent phases.
        "ISetting",
        "ISettingSetup",
        "OperationStatus",
        "NotificationType",
        "NotificationService",
        "Resilience",
        "PageBase"
    };

    /// <summary>Verifies that every non-exempt top-level type is referenced outside its declaring file.</summary>
    /// <param name="repoRoot">Repository root path.</param>
    /// <param name="csFiles">Parsed C# files under <c>MainProject</c> and <c>MyCoolHarness</c>.</param>
    /// <param name="violations">Destination violation list.</param>
    public static void AuditOrphanTypes(string repoRoot, IReadOnlyList<ParsedCsFile> csFiles, List<AuditViolation> violations)
    {
        Dictionary<string, string> nonCsCorpus = LoadMarkupCorpus(repoRoot);

        foreach (ParsedCsFile file in csFiles)
        {
            if (file.RelativePath.StartsWith("MainProject/UI/Elements/", StringComparison.OrdinalIgnoreCase)) continue;
            if (file.RelativePath.Contains("/Platforms/", StringComparison.OrdinalIgnoreCase)) continue;

            foreach (BaseTypeDeclarationSyntax typeDecl in file.Root.Members.SelectMany(CollectTopLevelTypes))
            {
                string typeName = typeDecl.Identifier.Text;
                if (ExemptTypeNames.Contains(typeName)) continue;

                Regex pattern = new($@"\b{Regex.Escape(typeName)}\b", RegexOptions.CultureInvariant);
                bool referenced = csFiles.Any(other =>
                    !string.Equals(other.RelativePath, file.RelativePath, StringComparison.OrdinalIgnoreCase) &&
                    pattern.IsMatch(other.Text));

                if (!referenced)
                {
                    referenced = nonCsCorpus.Values.Any(text => pattern.IsMatch(text));
                }

                if (!referenced)
                {
                    violations.Add(new AuditViolation("ORPHAN-TYPE", file.RelativePath, RoslynCodeAuditor.GetLine(typeDecl),
                        $"Top-level type '{typeName}' is not referenced in any other production file."));
                }
            }
        }
    }

    static IEnumerable<BaseTypeDeclarationSyntax> CollectTopLevelTypes(MemberDeclarationSyntax member)
    {
        if (member is BaseTypeDeclarationSyntax typeDecl)
        {
            yield return typeDecl;
        }
        else if (member is BaseNamespaceDeclarationSyntax ns)
        {
            foreach (BaseTypeDeclarationSyntax inner in ns.Members.SelectMany(CollectTopLevelTypes))
            {
                yield return inner;
            }
        }
    }

    static Dictionary<string, string> LoadMarkupCorpus(string repoRoot)
    {
        Dictionary<string, string> corpus = new(StringComparer.OrdinalIgnoreCase);
        string[] roots = [Path.Combine(repoRoot, "MainProject"), Path.Combine(repoRoot, "MyCoolHarness")];
        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
            {
                if (RoslynCodeAuditor.IsBuildOutputPath(path)) continue;
                string ext = Path.GetExtension(path);
                if (!ext.Equals(".razor", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".xaml", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                corpus[path] = File.ReadAllText(path);
            }
        }

        return corpus;
    }
}
