namespace MyCoolHarness.MainProject.Localization;

/// <summary>
/// User-facing UI strings with Turkish defaults.
/// <see cref="LocManager"/> writes these fields to <c>lang.tr.xml</c> and loads matching XML entries when a language is selected.
/// Every new public string field must also be added to <c>lang.en.xml</c> with matching placeholders.
/// </summary>
public static class Strings
{
    // Application.
    /// <summary>Application window and header title.</summary>
    public static string AppTitle = "MyCoolHarness";
    /// <summary>Short description of the application.</summary>
    public static string AppDescription = "Yerel ve bulut yapay zekâ çalışma alanı";

    // Language.
    /// <summary>Label for the interface language setting.</summary>
    public static string SettingLanguage = "Dil";
    /// <summary>Option label for following the operating system language.</summary>
    public static string LanguageSystem = "Windows'u izle";

    // Settings.
    /// <summary>Title of the settings dialog or section.</summary>
    public static string SettingsTitle = "Ayarlar";
    /// <summary>Confirmation message shown after settings are persisted.</summary>
    public static string SettingsSaved = "Ayarlar kaydedildi.";

    // Common commands.
    /// <summary>Primary save action label.</summary>
    public static string ButtonSave = "Kaydet";
    /// <summary>Cancel action label.</summary>
    public static string ButtonCancel = "Vazgeç";
    /// <summary>Retry action label.</summary>
    public static string ButtonRetry = "Yeniden dene";
    /// <summary>Close action label.</summary>
    public static string ButtonClose = "Kapat";
    /// <summary>Open folder action label.</summary>
    public static string ButtonOpenFolder = "Klasörü aç";

    // Operation status.
    /// <summary>Status text indicating the workspace is idle and ready.</summary>
    public static string StatusReady = "Hazır";
    /// <summary>Status text indicating an operation is running.</summary>
    public static string StatusWorking = "İşlem sürüyor.";
    /// <summary>Status text indicating an operation succeeded.</summary>
    public static string StatusCompleted = "İşlem tamamlandı.";
    /// <summary>Status text indicating an operation was canceled.</summary>
    public static string StatusCanceled = "İşlem iptal edildi.";
    /// <summary>Status text indicating an operation failed.</summary>
    public static string StatusFailed = "İşlem tamamlanamadı.";
    /// <summary>Formatted error text shown when settings cannot be loaded.</summary>
    public static string ErrorSettingsLoad = "Ayarlar yüklenemedi: {0}";
    /// <summary>Formatted error text shown when settings cannot be saved.</summary>
    public static string ErrorSettingsSave = "Ayarlar kaydedilemedi: {0}";
}
