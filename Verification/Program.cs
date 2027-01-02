namespace MyCoolHarness.Verification;

/// <summary>Entry point running the Roslyn AST, Razor/JS, localization, and runtime verification gates.</summary>
static class Program
{
    /// <summary>Executes the requested verification mode and returns exit code 0 only when zero violations occur.</summary>
    /// <param name="args">Optional mode flag: <c>--ast-only</c>, <c>--runtime-only</c>, or <c>--all</c>.</param>
    /// <returns>Zero when all executed checks pass; otherwise one.</returns>
    public static async Task<int> Main(string[] args)
    {
        bool runAst = true;
        bool runRuntime = true;
        if (args.Length > 0)
        {
            switch (args[0].Trim().ToLowerInvariant())
            {
                case "--ast-only":
                    runRuntime = false;
                    break;
                case "--runtime-only":
                    runAst = false;
                    break;
                case "--all":
                    break;
                default:
                    Console.Error.WriteLine($"Unknown argument '{args[0]}'. Use --ast-only, --runtime-only, or --all.");
                    return 1;
            }
        }

        string repoRoot = ResolveRepositoryRoot();
        List<AuditViolation> violations = [];
        RepoMetrics? metrics = null;
        if (runAst)
        {
            (List<AuditViolation> csViolations, int csCount, FileMetric? largestCs) = RoslynCodeAuditor.Audit(repoRoot);
            (List<AuditViolation> razorViolations, int razorCount, int cssRazorCount, int jsCount, FileMetric? largestRazor, FileMetric? largestCssRazor, int elementJsLines) =
                RazorAndJsAuditor.Audit(repoRoot);
            List<AuditViolation> locViolations = LocalizationAuditor.Audit(repoRoot);

            violations.AddRange(csViolations);
            violations.AddRange(razorViolations);
            violations.AddRange(locViolations);
            metrics = new RepoMetrics(csCount, razorCount, cssRazorCount, jsCount, largestCs, largestRazor, largestCssRazor, elementJsLines);
        }

        RuntimeTestSummary? runtimeSummary = runRuntime ? await RunAllRuntimeSuitesAsync() : null;
        Console.WriteLine(AuditReportFormatter.Format(violations, metrics, runtimeSummary));

        bool hasRuntimeFailures = runtimeSummary is { Failed: > 0 };
        return violations.Count > 0 || hasRuntimeFailures ? 1 : 0;
    }

    static async Task<RuntimeTestSummary> RunAllRuntimeSuitesAsync()
    {
        RuntimeTestSummary core = await RuntimeVerificationTests.RunAllAsync();
        RuntimeTestSummary features = await FeatureAndRegressionTests.RunAllAsync();
        RuntimeTestSummary providers = await ProviderAndCryptoTests.RunAllAsync();
        RuntimeTestSummary upgrades = await SessionAndGgufUpgradeTests.RunAllAsync();

        List<string> lines = [.. core.Lines, .. features.Lines, .. providers.Lines, .. upgrades.Lines];
        return new RuntimeTestSummary(
            core.Passed + features.Passed + providers.Passed + upgrades.Passed,
            core.Failed + features.Failed + providers.Failed + upgrades.Failed,
            lines);
    }

    static string ResolveRepositoryRoot()
    {
        DirectoryInfo? current = new(AppContext.BaseDirectory);
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "MyCoolHarness.slnx")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
