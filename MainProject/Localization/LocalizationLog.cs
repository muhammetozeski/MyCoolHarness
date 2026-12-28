namespace MyCoolHarness.MainProject.Localization;

/// <summary>
/// Routes localization engine diagnostics through the shared global logger.
/// </summary>
internal static class LocalizationLog
{
    const bool IsLogEnabled = true;

    internal static void App(string message) =>
        Log(message, isRun: IsLogEnabled && LocManager.IsLogEnabled);

    internal static void Error(string message, Exception exception) =>
        Log($"{message}{Environment.NewLine}{exception}", isRun: IsLogEnabled && LocManager.IsLogEnabled);
}
