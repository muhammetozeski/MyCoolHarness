using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MyCoolHarness.Verification;

/// <summary>Audits C# source files under <c>MainProject</c> and <c>MyCoolHarness</c> using Roslyn syntax trees.</summary>
static class RoslynCodeAuditor
{
    const int MaxCsFileLines = 550;
    const int MaxMethodLines = 95;

    static readonly string[] ForbiddenDemoTokens =
    [
        "BuildRichDemoSession",
        "ApplyVerificationStep",
        "DemoSessionFactory",
        "FakeProvider"
    ];

    static readonly string[] ForbiddenPersonalPaths =
    [
        @"C:\Users\Portakal",
        @"D:\!Muhammet",
        "MyCoolHarness_old"
    ];

    static readonly string[] ExemptEngineFiles =
    [
        "MainProject/Infrastructure/Settings.cs",
        "MainProject/Localization/LocManager.cs"
    ];

    /// <summary>Scans all non-build C# files in <c>MainProject</c> and <c>MyCoolHarness</c>.</summary>
    /// <param name="repoRoot">Absolute path to the repository root.</param>
    /// <returns>Discovered violations, total audited C# file count, and the largest non-Strings C# file metric.</returns>
    public static (List<AuditViolation> Violations, int CsCount, FileMetric? LargestCs) Audit(string repoRoot)
    {
        List<AuditViolation> violations = [];
        List<ParsedCsFile> parsedFiles = LoadSourceFiles(repoRoot);
        FileMetric? largestCs = null;

        foreach (ParsedCsFile file in parsedFiles)
        {
            if (!string.Equals(file.RelativePath, "MainProject/Localization/Strings.cs", StringComparison.OrdinalIgnoreCase))
            {
                if (file.LineCount > MaxCsFileLines)
                {
                    violations.Add(new AuditViolation("SIZE-CS", file.RelativePath, file.LineCount,
                        $"File has {file.LineCount} lines (limit {MaxCsFileLines})."));
                }

                if (largestCs is null || file.LineCount > largestCs.LineCount)
                {
                    largestCs = new FileMetric(file.RelativePath, file.LineCount);
                }
            }

            AuditFileSyntax(file, violations);
        }

        RoslynOrphanAuditor.AuditOrphanTypes(repoRoot, parsedFiles, violations);
        return (violations, parsedFiles.Count, largestCs);
    }

    static List<ParsedCsFile> LoadSourceFiles(string repoRoot)
    {
        List<ParsedCsFile> result = [];
        string[] roots = [Path.Combine(repoRoot, "MainProject"), Path.Combine(repoRoot, "MyCoolHarness")];
        CSharpParseOptions parseOptions = new(LanguageVersion.Preview);

        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (IsBuildOutputPath(path)) continue;
                string text = File.ReadAllText(path);
                string relativePath = ToRelativePath(repoRoot, path);
                SyntaxTree tree = CSharpSyntaxTree.ParseText(text, parseOptions, path);
                int lineCount = tree.GetText().Lines.Count;
                result.Add(new ParsedCsFile(relativePath, text, tree, tree.GetCompilationUnitRoot(), lineCount));
            }
        }

        return result;
    }

    static void AuditFileSyntax(ParsedCsFile file, List<AuditViolation> violations)
    {
        bool isCoreElementFile = file.RelativePath.StartsWith("MainProject/UI/Elements/Core/", StringComparison.OrdinalIgnoreCase);
        bool isExemptEngineFile = ExemptEngineFiles.Any(exempt => string.Equals(file.RelativePath, exempt, StringComparison.OrdinalIgnoreCase));

        CheckMethodSizes(file, violations);
        CheckForbiddenAttributesAndIdentifiers(file, isCoreElementFile, violations);
        CheckForbiddenStrings(file, violations);
        if (!isExemptEngineFile)
        {
            RoslynMemberRules.CheckRedundantPrivate(file, violations);
            RoslynMemberRules.CheckConstAtTop(file, violations);
            RoslynMemberRules.CheckRedundantIsLogEnabledIf(file, violations);
            RoslynMemberRules.CheckNoNullForgiving(file, violations);
        }

        if (!isExemptEngineFile && !isCoreElementFile)
        {
            RoslynMemberRules.CheckStaticLambdasAndMethods(file, violations);
        }
    }

    static void CheckMethodSizes(ParsedCsFile file, List<AuditViolation> violations)
    {
        foreach (SyntaxNode node in file.Root.DescendantNodes())
        {
            string? label = node switch
            {
                MethodDeclarationSyntax method => method.Identifier.Text,
                ConstructorDeclarationSyntax ctor => ctor.Identifier.Text,
                LocalFunctionStatementSyntax local => local.Identifier.Text,
                _ => null
            };
            if (label is null) continue;

            FileLinePositionSpan span = node.GetLocation().GetLineSpan();
            int length = span.EndLinePosition.Line - span.StartLinePosition.Line + 1;
            if (length > MaxMethodLines)
            {
                violations.Add(new AuditViolation("SIZE-METHOD", file.RelativePath, span.StartLinePosition.Line + 1,
                    $"'{label}' spans {length} lines (limit {MaxMethodLines})."));
            }
        }
    }

    static void CheckForbiddenAttributesAndIdentifiers(ParsedCsFile file, bool isCoreElementFile, List<AuditViolation> violations)
    {
        foreach (AttributeSyntax attribute in file.Root.DescendantNodes().OfType<AttributeSyntax>())
        {
            string name = attribute.Name.ToString();
            if (name.EndsWith("DllImport", StringComparison.Ordinal) || name.EndsWith("DllImportAttribute", StringComparison.Ordinal))
            {
                violations.Add(new AuditViolation("NO-DLLIMPORT", file.RelativePath, GetLine(attribute),
                    "DllImport is forbidden; use CsWin32 source generation instead."));
            }
        }

        if (isCoreElementFile) return;

        foreach (IdentifierNameSyntax identifier in file.Root.DescendantNodes().OfType<IdentifierNameSyntax>())
        {
            string name = identifier.Identifier.Text;
            if (name is "IJSRuntime" or "IJSObjectReference")
            {
                violations.Add(new AuditViolation("NO-IJS-LEAK", file.RelativePath, GetLine(identifier),
                    $"'{name}' is only allowed under MainProject/UI/Elements/Core/."));
            }
        }
    }

    static void CheckForbiddenStrings(ParsedCsFile file, List<AuditViolation> violations)
    {
        foreach (SyntaxToken token in file.Root.DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.IdentifierToken))
            {
                foreach (string demoToken in ForbiddenDemoTokens)
                {
                    if (string.Equals(token.ValueText, demoToken, StringComparison.Ordinal))
                    {
                        violations.Add(new AuditViolation("NO-DEMO-PROD", file.RelativePath, GetLine(token),
                            $"Demo or fake symbol '{demoToken}' is forbidden in production code."));
                    }
                }
            }

            if (token.IsKind(SyntaxKind.StringLiteralToken) ||
                token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken) ||
                token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken) ||
                token.IsKind(SyntaxKind.InterpolatedStringTextToken))
            {
                string text = token.ValueText;
                foreach (string demoToken in ForbiddenDemoTokens)
                {
                    if (text.Contains(demoToken, StringComparison.Ordinal))
                    {
                        violations.Add(new AuditViolation("NO-DEMO-PROD", file.RelativePath, GetLine(token),
                            $"Demo or fake token '{demoToken}' is forbidden in production code."));
                    }
                }

                foreach (string personalPath in ForbiddenPersonalPaths)
                {
                    if (text.Contains(personalPath, StringComparison.OrdinalIgnoreCase))
                    {
                        violations.Add(new AuditViolation("NO-PERSONAL-PATH", file.RelativePath, GetLine(token),
                            $"Hardcoded personal path '{personalPath}' is forbidden in production code."));
                    }
                }
            }
        }
    }

    /// <summary>Checks whether a path resides inside a compiler <c>bin</c> or <c>obj</c> directory.</summary>
    /// <param name="path">Full file path.</param>
    /// <returns>True when the path contains a build output folder segment.</returns>
    public static bool IsBuildOutputPath(string path) =>
        path.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase) ||
        path.Contains(@"\obj\", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/bin/", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/obj/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Converts an absolute path to a forward-slash path relative to <paramref name="repoRoot"/>.</summary>
    /// <param name="repoRoot">Repository root directory.</param>
    /// <param name="fullPath">Absolute target file path.</param>
    /// <returns>Normalized repository-relative path.</returns>
    public static string ToRelativePath(string repoRoot, string fullPath) =>
        Path.GetRelativePath(repoRoot, fullPath).Replace('\\', '/');

    /// <summary>Returns the one-based start line of a syntax node.</summary>
    /// <param name="node">Target syntax node.</param>
    /// <returns>One-based line number.</returns>
    public static int GetLine(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    /// <summary>Returns the one-based start line of a syntax token.</summary>
    /// <param name="token">Target syntax token.</param>
    /// <returns>One-based line number.</returns>
    public static int GetLine(SyntaxToken token) => token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
}

/// <summary>Holds a parsed C# file along with its relative path and line count.</summary>
/// <param name="RelativePath">Normalized path relative to the repository root.</param>
/// <param name="Text">Raw source text.</param>
/// <param name="Tree">Roslyn syntax tree.</param>
/// <param name="Root">Root compilation unit syntax node.</param>
/// <param name="LineCount">Total physical line count.</param>
sealed record ParsedCsFile(string RelativePath, string Text, SyntaxTree Tree, CompilationUnitSyntax Root, int LineCount);
