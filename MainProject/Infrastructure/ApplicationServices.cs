using System.Globalization;
using System.Reflection;
using System.Xml.Linq;
using MyCoolHarness.MainProject.Constants.ThemeConstants;
using MyCoolHarness.MainProject.Localization;
using static MyCoolHarness.MainProject.Infrastructure.ExceptionBoundary;

namespace MyCoolHarness.MainProject.Infrastructure;

/// <summary>
/// Connects portable settings, logging activation, and localization initialization at application startup.
/// </summary>
public static class ApplicationServices
{
    const bool IsLogEnabled = true;
    static readonly object InitializationLock = new();
    static bool Initialized;

    /// <summary>Loads portable settings and prepares shipped language files once per process.</summary>
    /// <returns>The initialization outcome with any final failure already logged and contained.</returns>
    public static OperationResult<bool> Initialize() => RunSafely(static () =>
    {
        lock (InitializationLock)
        {
            if (Initialized)
            {
                return;
            }

            Directory.CreateDirectory(AppPaths.UserData);
            SettingsManager.LoadSettings(AppPaths.ConfigFilePath);
            ThemeManager.ApplyByName(Settings.ThemeName.Value);
            ActivateLogging = Settings.EnableLogging.Value;
            LocManager.Init(Settings.Language.Value);
            SettingsManagerSettings.IsTurkish = LocManager.Current == "tr";
            ValidateLanguageFile("tr");
            ValidateLanguageFile("en");
            ValidateAppliedLanguage(LocManager.Resolve(Settings.Language.Value));
            Initialized = true;
            Log($"Application initialized; root={AppPaths.Root}; language={LocManager.Current}; settings={SettingsManager.GetAllSettings().Length}", isRun: IsLogEnabled);
        }
    });

    /// <summary>Persists all registered settings through the final exception boundary.</summary>
    /// <returns>The save outcome; callers must check <see cref="OperationResult{T}.Succeeded"/> before confirming success.</returns>
    public static OperationResult<bool> SaveSettings() => RunSafely(static () =>
    {
        Directory.CreateDirectory(AppPaths.UserData);
        SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        ActivateLogging = Settings.EnableLogging.Value;
        Log($"Settings saved; path={AppPaths.ConfigFilePath}; count={SettingsManager.GetAllSettings().Length}", isRun: IsLogEnabled);
    });

    /// <summary>Applies a validated language file and optionally persists the selection.</summary>
    /// <param name="code">Language code or <c>system</c> to follow the OS display language.</param>
    /// <param name="persist">Whether to persist the new language choice in config.txt.</param>
    /// <returns>The resolved language code or the contained failure.</returns>
    public static OperationResult<string> ChangeLanguage(string code, bool persist = true) => RunSafely(() =>
    {
        string resolvedLanguage = LocManager.Resolve(code);
        ValidateLanguageFile(resolvedLanguage);
        LocManager.Apply(code);
        SettingsManagerSettings.IsTurkish = LocManager.Current == "tr";
        ValidateAppliedLanguage(resolvedLanguage);
        if (persist)
        {
            Settings.Language.Value = code;
            SettingsManager.SaveSettings(AppPaths.ConfigFilePath);
        }

        Log($"Language changed; selection={code}; active={LocManager.Current}; persisted={persist}", isRun: IsLogEnabled);

        return LocManager.Current;
    });

    static Dictionary<string, string> ValidateLanguageFile(string language)
    {
        _ = CultureInfo.GetCultureInfo(language);
        string path = Path.Combine(AppPaths.UserData, $"lang.{language}.xml");
        XDocument document = XDocument.Load(path);
        if (document.Root?.Name != "strings")
        {
            throw new InvalidDataException($"Invalid language document: {path}");
        }

        Dictionary<string, string> values = document.Root.Elements("s").ToDictionary(
            element => element.Attribute("name")?.Value ?? throw new InvalidDataException($"A language entry has no name: {path}"),
            static element => element.Value.Replace("\\n", "\n"), StringComparer.Ordinal);

        foreach (FieldInfo field in typeof(Strings).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType == typeof(string) && !values.ContainsKey(field.Name))
            {
                throw new InvalidDataException($"Language {language} is missing {field.Name}.");
            }
        }

        return values;
    }

    static void ValidateAppliedLanguage(string language)
    {
        Dictionary<string, string> values = ValidateLanguageFile(language);
        if (LocManager.Current != language)
        {
            throw new InvalidDataException($"Expected language {language}, received {LocManager.Current}.");
        }

        foreach (FieldInfo field in typeof(Strings).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.FieldType == typeof(string) && !Equals(field.GetValue(null), values[field.Name]))
            {
                throw new InvalidDataException($"Language {language} was not applied to {field.Name}.");
            }
        }
    }
}
