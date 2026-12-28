namespace MyCoolHarness.Verification;

/// <summary>Represents a single architecture or coding-rule violation discovered during auditing.</summary>
/// <param name="RuleId">Short stable rule identifier such as <c>SIZE-CS</c> or <c>NO-HEX-IN-RAZOR</c>.</param>
/// <param name="FilePath">Repository-relative path of the offending file.</param>
/// <param name="Line">One-based line number where the violation occurs.</param>
/// <param name="Message">Concrete description of the violation.</param>
public sealed record AuditViolation(string RuleId, string FilePath, int Line, string Message);

/// <summary>Tracks line-count metrics for a single audited source file.</summary>
/// <param name="RelativePath">Repository-relative file path.</param>
/// <param name="LineCount">Total physical line count of the file.</param>
public sealed record FileMetric(string RelativePath, int LineCount);

/// <summary>Stores aggregate repository metrics printed when verification finishes.</summary>
/// <param name="CsFileCount">Number of audited C# source files.</param>
/// <param name="RazorFileCount">Number of audited non-CSS Razor files.</param>
/// <param name="CssRazorFileCount">Number of audited <c>*Css.razor</c> files.</param>
/// <param name="JsFileCount">Number of discovered JavaScript files.</param>
/// <param name="LargestCs">Largest non-generated, non-Strings C# file metric.</param>
/// <param name="LargestRazor">Largest non-CSS Razor file metric.</param>
/// <param name="LargestCssRazor">Largest <c>*Css.razor</c> file metric.</param>
/// <param name="ElementJsLines">Line count of <c>MainProject/wwwroot/ui/element.js</c>, or zero if absent.</param>
public sealed record RepoMetrics(
    int CsFileCount,
    int RazorFileCount,
    int CssRazorFileCount,
    int JsFileCount,
    FileMetric? LargestCs,
    FileMetric? LargestRazor,
    FileMetric? LargestCssRazor,
    int ElementJsLines);

/// <summary>Summarizes the outcome of the in-process runtime verification suite.</summary>
/// <param name="Passed">Number of passed runtime tests.</param>
/// <param name="Failed">Number of failed runtime tests.</param>
/// <param name="Lines">Per-test status lines.</param>
public sealed record RuntimeTestSummary(int Passed, int Failed, IReadOnlyList<string> Lines);

/// <summary>Formats audit violations, repository metrics, and runtime test outcomes for console output.</summary>
static class AuditReportFormatter
{
    /// <summary>Formats all collected violations and summary metrics into readable console text.</summary>
    /// <param name="violations">All violations returned by static auditors.</param>
    /// <param name="metrics">Collected repository size and file-count metrics, if AST auditing ran.</param>
    /// <param name="runtimeSummary">Runtime test results, if runtime verification ran.</param>
    /// <returns>Multi-line verification report text.</returns>
    public static string Format(
        IReadOnlyList<AuditViolation> violations,
        RepoMetrics? metrics,
        RuntimeTestSummary? runtimeSummary)
    {
        List<string> output = [];
        if (violations.Count > 0)
        {
            output.Add($"FAIL: {violations.Count} static violation(s) found.");
            foreach (AuditViolation violation in violations)
            {
                output.Add($"  [{violation.RuleId}] {violation.FilePath}:{violation.Line} - {violation.Message}");
            }
        }
        else if (metrics is not null)
        {
            output.Add("PASS: 0 static architecture violations.");
        }

        if (metrics is not null)
        {
            output.Add($"Metrics: .cs={metrics.CsFileCount}, .razor={metrics.RazorFileCount}, *Css.razor={metrics.CssRazorFileCount}, .js={metrics.JsFileCount}");
            output.Add($"  Largest .cs: {FormatMetric(metrics.LargestCs)}");
            output.Add($"  Largest .razor: {FormatMetric(metrics.LargestRazor)}");
            output.Add($"  Largest *Css.razor: {FormatMetric(metrics.LargestCssRazor)}");
            output.Add($"  element.js lines: {metrics.ElementJsLines}");
        }

        if (runtimeSummary is not null)
        {
            foreach (string line in runtimeSummary.Lines)
            {
                output.Add(line);
            }

            output.Add($"Runtime tests: {runtimeSummary.Passed}/{runtimeSummary.Passed + runtimeSummary.Failed} passed.");
        }

        return string.Join(Environment.NewLine, output);
    }

    static string FormatMetric(FileMetric? metric) =>
        metric is null ? "none" : $"{metric.RelativePath} ({metric.LineCount} lines)";
}
