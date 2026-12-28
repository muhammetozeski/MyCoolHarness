using System.Reflection;

namespace MyCoolHarness.MainProject.Infrastructure;

/// <summary>
/// Resolves portable application paths from the executing payload directory, including an AppData layout.
/// </summary>
public static class AppPaths
{
    internal const bool IsLogEnabled = true;

    /// <summary>Directory containing the executing application binaries.</summary>
    public static readonly string PayloadDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);

    /// <summary>Portable application root folder; resolves to the parent directory when running inside AppData.</summary>
    public static readonly string Root = string.Equals(Path.GetFileName(PayloadDirectory), "AppData", StringComparison.OrdinalIgnoreCase)
        ? Directory.GetParent(PayloadDirectory)?.FullName ?? PayloadDirectory
        : PayloadDirectory;

    /// <summary>Root directory for regenerable application caches and logs.</summary>
    public static readonly string AppCache = Path.Combine(Root, "AppCache");

    /// <summary>Root directory for persistent user configuration, sessions, and skills.</summary>
    public static readonly string UserData = Path.Combine(Root, "UserData");

    /// <summary>Root directory for regenerable user-scoped caches.</summary>
    public static readonly string UserCache = Path.Combine(Root, "UserCache");

    /// <summary>Directory for rolling diagnostic log files.</summary>
    public static readonly string LogsDirectory = Path.Combine(AppCache, "Logs");

    /// <summary>Directory for diagnostic snapshots and crash reports.</summary>
    public static readonly string DiagnosticsDirectory = Path.Combine(AppCache, "Diagnostics");

    /// <summary>Directory reserved for the Blazor WebView2 user data cache.</summary>
    public static readonly string BlazorWebViewCacheDirectory = Path.Combine(AppCache, "WebView2");

    /// <summary>Persistent WebView2 profile folder for the AI Studio browser integration.</summary>
    public static readonly string AiStudioBrowserProfileDirectory = Path.Combine(UserData, "AiStudioBrowserProfile");

    /// <summary>Directory storing encrypted chat sessions.</summary>
    public static readonly string SessionsDirectory = Path.Combine(UserData, "Sessions");

    /// <summary>Directory storing local user-installed skills.</summary>
    public static readonly string SkillsDirectory = Path.Combine(UserData, "Skills");

    /// <summary>Safe default workspace directory created when no valid custom directory is configured.</summary>
    public static readonly string DefaultWorkspaceDirectory = Path.Combine(UserData, "Workspace");

    /// <summary>Full path to the portable key-value configuration file.</summary>
    public static readonly string ConfigFilePath = Path.Combine(UserData, AppConstants.ConfigFileName);

    /// <summary>Version string stamped onto shipped localization files to trigger refresh on upgrades.</summary>
    public static readonly string PayloadVersion = (Assembly.GetEntryAssembly() ?? typeof(AppPaths).Assembly)
        .GetName().Version?.ToString() ?? "2.0.0.0";

    /// <summary>
    /// Determines whether the provided path points to an unsafe default working directory such as Windows system folders,
    /// the application payload folder, or the portable root itself.
    /// </summary>
    /// <param name="path">Candidate working directory path to evaluate.</param>
    /// <returns>True if the path is empty, invalid, or restricted; otherwise false.</returns>
    public static bool IsUnsafeDefaultWorkingDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return true;
        }

        string normalized;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch
        {
            return true;
        }

        string windowsDir = Path.TrimEndingDirectorySeparator(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        if (IsEqualOrUnder(normalized, windowsDir) ||
            normalized.StartsWith(@"C:\Windows", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains(@"\System32", StringComparison.OrdinalIgnoreCase) ||
            normalized.Contains(@"\SysWOW64", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string normalizedPayload = Path.TrimEndingDirectorySeparator(Path.GetFullPath(PayloadDirectory));
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Root));

        return IsEqualOrUnder(normalized, normalizedPayload) ||
               string.Equals(normalized, normalizedRoot, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves a safe default working directory, creating <see cref="DefaultWorkspaceDirectory"/> whenever the configured path is missing or unsafe.
    /// </summary>
    /// <param name="configuredDirectory">Optional user-configured directory path.</param>
    /// <returns>A validated full directory path ready for workspace operations.</returns>
    public static string ResolveDefaultWorkingDirectory(string? configuredDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredDirectory) && !IsUnsafeDefaultWorkingDirectory(configuredDirectory))
        {
            string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(configuredDirectory));
            if (Directory.Exists(fullPath))
            {
                return fullPath;
            }
        }

        Directory.CreateDirectory(DefaultWorkspaceDirectory);
        return DefaultWorkspaceDirectory;
    }

    static bool IsEqualOrUnder(string candidate, string target) =>
        string.Equals(candidate, target, StringComparison.OrdinalIgnoreCase) ||
        candidate.StartsWith(target + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
