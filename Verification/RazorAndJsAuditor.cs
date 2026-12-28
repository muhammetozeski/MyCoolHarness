using System.Text.RegularExpressions;

namespace MyCoolHarness.Verification;

/// <summary>Audits Razor components, <c>*Css.razor</c> stylesheets, CSS roots, and JavaScript policy compliance.</summary>
static partial class RazorAndJsAuditor
{
    const int MaxRazorLines = 400;
    const int MaxCssRazorLines = 350;
    const int MaxElementJsLines = 110;
    const string ExpectedJsPath = "MainProject/wwwroot/ui/element.js";

    static readonly string[] ForbiddenJsTokens =
    [
        "navigator.clipboard",
        "data-drag-handle",
        "data-resize-handle",
        "topModalZIndex",
        "topBaseZIndex"
    ];

    [GeneratedRegex(@"(?s)@\*.*?\*@|<!--.*?-->")]
    private static partial Regex RazorCommentsRegex();

    [GeneratedRegex(@"<\s*(button|input|select|textarea)(?=[\s>/])", RegexOptions.IgnoreCase)]
    private static partial Regex RawHtmlControlRegex();

    [GeneratedRegex(@"(?<!&)#(?:[0-9a-fA-F]{3}|[0-9a-fA-F]{4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})(?![0-9a-zA-Z_-])")]
    private static partial Regex HexColorRegex();

    [GeneratedRegex(@"opacity\s*:\s*0\.")]
    private static partial Regex LowOpacityRegex();

    /// <summary>Runs all Razor, stylesheet, and JavaScript architecture checks.</summary>
    /// <param name="repoRoot">Absolute path to the repository root.</param>
    /// <returns>Violations and collected file-count/size metrics.</returns>
    public static (
        List<AuditViolation> Violations,
        int RazorCount,
        int CssRazorCount,
        int JsCount,
        FileMetric? LargestRazor,
        FileMetric? LargestCssRazor,
        int ElementJsLines) Audit(string repoRoot)
    {
        List<AuditViolation> violations = [];
        int razorCount = 0;
        int cssRazorCount = 0;
        FileMetric? largestRazor = null;
        FileMetric? largestCssRazor = null;

        string[] roots = [Path.Combine(repoRoot, "MainProject"), Path.Combine(repoRoot, "MyCoolHarness")];
        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories))
            {
                if (RoslynCodeAuditor.IsBuildOutputPath(path)) continue;
                string relativePath = RoslynCodeAuditor.ToRelativePath(repoRoot, path);

                if (path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".razor.css", StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add(new AuditViolation("NO-CSHTML-OR-ISOLATED-CSS", relativePath, 1,
                        "Use Css.razor style companions instead of .cshtml or isolated .razor.css files."));
                    continue;
                }

                if (!path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)) continue;
                string text = File.ReadAllText(path);
                int lineCount = CountLines(text);
                bool isCssRazor = path.EndsWith("Css.razor", StringComparison.OrdinalIgnoreCase);

                if (isCssRazor)
                {
                    cssRazorCount++;
                    if (lineCount > MaxCssRazorLines)
                    {
                        violations.Add(new AuditViolation("SIZE-CSS-RAZOR", relativePath, lineCount,
                            $"Stylesheet component has {lineCount} lines (limit {MaxCssRazorLines})."));
                    }

                    if (largestCssRazor is null || lineCount > largestCssRazor.LineCount)
                    {
                        largestCssRazor = new FileMetric(relativePath, lineCount);
                    }
                }
                else
                {
                    razorCount++;
                    if (lineCount > MaxRazorLines)
                    {
                        violations.Add(new AuditViolation("SIZE-RAZOR", relativePath, lineCount,
                            $"Razor component has {lineCount} lines (limit {MaxRazorLines})."));
                    }

                    if (largestRazor is null || lineCount > largestRazor.LineCount)
                    {
                        largestRazor = new FileMetric(relativePath, lineCount);
                    }
                }

                AuditRazorContent(relativePath, text, isCssRazor, violations);
            }
        }

        CheckRootStyles(repoRoot, violations);
        (int jsCount, int elementJsLines) = AuditJavaScript(repoRoot, violations);
        return (violations, razorCount, cssRazorCount, jsCount, largestRazor, largestCssRazor, elementJsLines);
    }

    static void AuditRazorContent(string relativePath, string text, bool isCssRazor, List<AuditViolation> violations)
    {
        string stripped = StripCommentsPreservingLines(text);
        string[] lines = stripped.Split('\n');
        bool isCoreElement = relativePath.StartsWith("MainProject/UI/Elements/Core/", StringComparison.OrdinalIgnoreCase);
        bool isPageOrComponent =
            relativePath.StartsWith("MainProject/UI/Pages/", StringComparison.OrdinalIgnoreCase) ||
            relativePath.StartsWith("MainProject/UI/Components/", StringComparison.OrdinalIgnoreCase);

        bool inKeyframes = false;
        int keyframeBraceDepth = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            int lineNumber = i + 1;

            if (isPageOrComponent && RawHtmlControlRegex().IsMatch(line))
            {
                violations.Add(new AuditViolation("NO-RAW-HTML-CONTROLS", relativePath, lineNumber,
                    "Use shared Core/UI button, input, or select components instead of raw HTML controls."));
            }

            if (!isCoreElement && (line.Contains("IJSRuntime", StringComparison.Ordinal) || line.Contains("IJSObjectReference", StringComparison.Ordinal)))
            {
                violations.Add(new AuditViolation("NO-IJS-LEAK-RAZOR", relativePath, lineNumber,
                    "IJSRuntime and IJSObjectReference are only allowed under MainProject/UI/Elements/Core/."));
            }

            if (HexColorRegex().IsMatch(line))
            {
                violations.Add(new AuditViolation("NO-HEX-IN-RAZOR", relativePath, lineNumber,
                    "Replace hardcoded hex color with an AppColors/AppTheme token."));
            }

            if (!isCssRazor) continue;

            if (line.Contains("@keyframes", StringComparison.OrdinalIgnoreCase))
            {
                inKeyframes = true;
                keyframeBraceDepth = 0;
            }

            if (inKeyframes)
            {
                keyframeBraceDepth += line.Count(static ch => ch == '{') - line.Count(static ch => ch == '}');
                if (keyframeBraceDepth <= 0 && line.Contains('}')) inKeyframes = false;
                continue;
            }

            if (LowOpacityRegex().IsMatch(line) && !line.Contains("non-clickable", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(new AuditViolation("NO-LOW-OPACITY-CLICKABLE", relativePath, lineNumber,
                    "Avoid opacity: 0.x outside @keyframes unless marked /* non-clickable */."));
            }
        }
    }

    static void CheckRootStyles(string repoRoot, List<AuditViolation> violations)
    {
        string[] roots =
        [
            "MainProject/UI/Layout/MainLayoutCss.razor",
            "MyCoolHarness/wwwroot/app.css"
        ];

        foreach (string relativePath in roots)
        {
            string fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath)) continue;
            string text = File.ReadAllText(fullPath);

            if (text.Contains("!important", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(new AuditViolation("NO-IMPORTANT-ROOT", relativePath, 1,
                    "Root stylesheet must not use '!important'."));
            }

            if (!text.Contains("transparent", StringComparison.OrdinalIgnoreCase))
            {
                violations.Add(new AuditViolation("NO-IMPORTANT-ROOT", relativePath, 1,
                    "Root stylesheet must keep a transparent background."));
            }
        }
    }

    static (int JsCount, int ElementJsLines) AuditJavaScript(string repoRoot, List<AuditViolation> violations)
    {
        int jsCount = 0;
        int elementJsLines = 0;
        string[] roots = [Path.Combine(repoRoot, "MainProject"), Path.Combine(repoRoot, "MyCoolHarness")];

        foreach (string root in roots)
        {
            if (!Directory.Exists(root)) continue;
            foreach (string path in Directory.EnumerateFiles(root, "*.js", SearchOption.AllDirectories))
            {
                if (RoslynCodeAuditor.IsBuildOutputPath(path)) continue;
                jsCount++;
                string relativePath = RoslynCodeAuditor.ToRelativePath(repoRoot, path);
                string text = File.ReadAllText(path);
                int lineCount = CountLines(text);

                if (!string.Equals(relativePath, ExpectedJsPath, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add(new AuditViolation("SINGLE-JS", relativePath, 1,
                        $"Only '{ExpectedJsPath}' is allowed in the repository."));
                    continue;
                }

                elementJsLines = lineCount;
                if (lineCount > MaxElementJsLines)
                {
                    violations.Add(new AuditViolation("SINGLE-JS", relativePath, lineCount,
                        $"'{ExpectedJsPath}' has {lineCount} lines (limit {MaxElementJsLines})."));
                }

                foreach (string token in ForbiddenJsTokens)
                {
                    if (text.Contains(token, StringComparison.Ordinal))
                    {
                        violations.Add(new AuditViolation("JS-POLICY-FORBIDDEN", relativePath, 1,
                            $"Forbidden JavaScript policy token '{token}' found in element.js."));
                    }
                }
            }
        }

        if (jsCount == 0)
        {
            violations.Add(new AuditViolation("SINGLE-JS", ExpectedJsPath, 1,
                $"Expected '{ExpectedJsPath}' was not found."));
        }

        return (jsCount, elementJsLines);
    }

    static string StripCommentsPreservingLines(string text) =>
        RazorCommentsRegex().Replace(text, static match => new string('\n', match.Value.Count(static ch => ch == '\n')));

    static int CountLines(string text)
    {
        if (text.Length == 0) return 0;
        int count = 1 + text.Count(static ch => ch == '\n');
        return text.EndsWith('\n') ? count - 1 : count;
    }
}
