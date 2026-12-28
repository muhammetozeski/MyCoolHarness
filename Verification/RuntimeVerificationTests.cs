using MyCoolHarness.MainProject.Constants;
using MyCoolHarness.MainProject.Infrastructure;
using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.zTests;

namespace MyCoolHarness.Verification;

/// <summary>Executes in-process runtime checks covering paths, settings, localization, logging, and resilience.</summary>
static class RuntimeVerificationTests
{
    const string TempRoot = @"C:\C\MyCoolHarnessBuildTemp\RuntimeTests";

    /// <summary>Runs every runtime verification test using an isolated temporary directory.</summary>
    /// <returns>Summary of passed and failed tests with descriptive status lines.</returns>
    public static async Task<RuntimeTestSummary> RunAllAsync()
    {
        string testDir = Path.Combine(TempRoot, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDir);

        (string Name, Func<Task> Body)[] tests =
        [
            ("AppPathsWorkingDirectoryGuard", () => Task.Run(() => TestAppPaths(testDir))),
            ("SettingsContractAndPersistence", () => Task.Run(() => TestSettings(testDir))),
            ("LocManagerLanguageSwitch", () => Task.Run(TestLocManager)),
            ("LoggerEphemeralScope", () => Task.Run(TestLoggerEphemeralScope)),
            ("ExceptionBoundaryAndResilience", TestExceptionBoundaryAndResilienceAsync)
        ];

        int passed = 0;
        int failed = 0;
        List<string> lines = [];

        foreach ((string name, Func<Task> body) in tests)
        {
            try
            {
                await body();
                passed++;
                lines.Add($"  [PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                lines.Add($"  [FAIL] {name}: {ex.Message}");
            }
        }

        return new RuntimeTestSummary(passed, failed, lines);
    }

    static void TestAppPaths(string testDir)
    {
        Assert(AppPaths.IsUnsafeDefaultWorkingDirectory(@"C:\Windows\System32"), "System32 must be treated as unsafe.");
        Assert(AppPaths.IsUnsafeDefaultWorkingDirectory(AppPaths.PayloadDirectory), "PayloadDirectory must be treated as unsafe.");
        Assert(AppPaths.IsUnsafeDefaultWorkingDirectory(AppPaths.Root), "Root must be treated as unsafe.");

        string safeDir = Path.Combine(testDir, "SafeWorkspace");
        Directory.CreateDirectory(safeDir);
        Assert(string.Equals(AppPaths.ResolveDefaultWorkingDirectory(safeDir), Path.TrimEndingDirectorySeparator(Path.GetFullPath(safeDir)),
            StringComparison.OrdinalIgnoreCase), "Safe explicit directory should be returned unchanged.");
        Assert(string.Equals(AppPaths.ResolveDefaultWorkingDirectory(@"C:\Windows\System32"), AppPaths.DefaultWorkspaceDirectory,
            StringComparison.OrdinalIgnoreCase), "Unsafe directory must fall back to DefaultWorkspaceDirectory.");
    }

    static void TestSettings(string testDir)
    {
        Assert(Settings.MinimumClickableAlpha is Setting<byte>, "MinimumClickableAlpha must be Setting<byte>.");
        Assert(Settings.MinimumClickableAlpha.DefaultValue == AppConstants.DefaultMinimumClickableAlpha &&
               Settings.MinimumClickableAlpha.DefaultValue == 255, "Default MinimumClickableAlpha must be 255.");
        Assert(Settings.ActiveModelId.DefaultValue == "gemini-4-neon", "Default ActiveModelId must be gemini-4-neon.");
        Assert(Settings.CustomSystemPrompt.DefaultValue == string.Empty, "CustomSystemPrompt default must be empty.");
        Assert(Settings.GeminiApiBaseUrl.DefaultValue == string.Empty, "GeminiApiBaseUrl default must be empty.");
        Assert(Math.Abs(Settings.Temperature.DefaultValue - 0.7) < 0.0001, "Temperature default must be 0.7.");
        Assert(Settings.MaxOutputTokens.DefaultValue == 65536, "MaxOutputTokens default must be 65536.");

        string configPath = Path.Combine(testDir, "config.txt");
        bool eventRaised = false;
        Action handler = () => eventRaised = true;
        SettingsManager.SettingsSaved += handler;
        try
        {
            Settings.MinimumClickableAlpha.Value = 180;
            Settings.CustomSystemPrompt.Value = "TestPrompt";
            Settings.Temperature.Value = 0.35;
            Settings.MaxOutputTokens.Value = 8192;
            SettingsManager.SaveSettings(configPath);
            Assert(eventRaised, "SaveSettings must raise SettingsSaved.");

            SettingsManager.ResetAllToDefaults();
            Assert(Settings.MinimumClickableAlpha.Value == 255, "ResetAllToDefaults must restore MinimumClickableAlpha.");

            SettingsManager.LoadSettings(configPath);
            Assert(Settings.MinimumClickableAlpha.Value == 180, "Loaded MinimumClickableAlpha must match saved byte value.");
            Assert(Settings.CustomSystemPrompt.Value == "TestPrompt", "Loaded CustomSystemPrompt must match saved value.");
            Assert(Math.Abs(Settings.Temperature.Value - 0.35) < 0.0001, "Loaded Temperature must match saved value.");
            Assert(Settings.MaxOutputTokens.Value == 8192, "Loaded MaxOutputTokens must match saved value.");
        }
        finally
        {
            SettingsManager.SettingsSaved -= handler;
            SettingsManager.ResetAllToDefaults();
        }
    }

    static void TestLocManager()
    {
        int changeCount = 0;
        Action handler = () => changeCount++;
        LocManager.LanguageChanged += handler;
        try
        {
            LocManager.Init("tr");
            Assert(LocManager.Current == "tr" && Strings.SettingsTitle == "Ayarlar", "Initial Turkish localization failed.");

            LocManager.Apply("en");
            Assert(LocManager.Current == "en" && Strings.SettingsTitle == "Settings", "Switching to English failed.");

            LocManager.Apply("tr");
            Assert(LocManager.Current == "tr" && Strings.SettingsTitle == "Ayarlar", "Switching back to Turkish failed.");
            Assert(changeCount >= 3, $"LanguageChanged should fire on each apply (actual={changeCount}).");
        }
        finally
        {
            LocManager.LanguageChanged -= handler;
        }
    }

    static int CountLinesShared(string path)
    {
        if (!File.Exists(path)) return 0;
        using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(fs);
        int count = 0;
        while (reader.ReadLine() is not null) count++;
        return count;
    }

    static void TestLoggerEphemeralScope()
    {
        string logPath = Logger.LogFileName;
        int linesBefore = CountLinesShared(logPath);
        string marker = "EPHEMERAL_MARKER_" + Guid.NewGuid().ToString("N");

        using (Logger.BeginEphemeralScope())
        {
            Assert(Logger.IsInEphemeralScope, "IsInEphemeralScope must be true inside scope.");
            Logger.Log(marker, PrintToConsole: false, WriteToDisk: true);
            Thread.Sleep(50);
        }

        Assert(!Logger.IsInEphemeralScope, "IsInEphemeralScope must reset after scope disposal.");
        int linesAfter = CountLinesShared(logPath);
        Assert(linesAfter == linesBefore, $"Ephemeral scope must write 0 lines to disk (before={linesBefore}, after={linesAfter}).");
        Assert(!Logger.GetAllLogsText().Contains(marker, StringComparison.Ordinal), "Ephemeral marker must not be retained in memory buffers.");
    }

    static async Task TestExceptionBoundaryAndResilienceAsync()
    {
        OperationResult<int> failed = ExceptionBoundary.RunSafely<int>(static () => throw new InvalidOperationException("Boom"));
        Assert(!failed.Succeeded && failed.Status == OperationStatus.Failed && failed.Error is InvalidOperationException,
            "ExceptionBoundary.RunSafely must capture thrown exceptions.");

        int attempts = 0;
        int value = await Resilience.ExecuteResilientlyAsync(
            token =>
            {
                attempts++;
                if (attempts < 3) throw new IOException("Transient");
                return Task.FromResult(42);
            },
            static ex => ex is IOException,
            retryCount: 2,
            retryDelay: TimeSpan.FromMilliseconds(5));
        Assert(value == 42 && attempts == 3, $"Resilience should succeed on attempt 3 (actual attempts={attempts}, value={value}).");

        using CancellationTokenSource cts = new();
        cts.Cancel();
        int canceledAttempts = 0;
        OperationResult<int> canceled = await ExceptionBoundary.RunSafelyAsync(
            token => Resilience.ExecuteResilientlyAsync(
                innerToken =>
                {
                    canceledAttempts++;
                    innerToken.ThrowIfCancellationRequested();
                    return Task.FromResult(1);
                },
                static _ => true,
                cancellationToken: token,
                retryCount: 3,
                retryDelay: TimeSpan.FromMilliseconds(5)),
            cancellationToken: cts.Token);
        Assert(canceled.Status == OperationStatus.Canceled && canceledAttempts == 0,
            $"Canceled operation must stop without retrying (status={canceled.Status}, attempts={canceledAttempts}).");
    }

    static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
