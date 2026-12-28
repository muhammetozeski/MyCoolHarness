using System.Globalization;
using System.Reflection;
using System.Text;
using System.Xml.Linq;

namespace MyCoolHarness.MainProject.Localization;

/// <summary>
/// Drives runtime localization for <see cref="Strings"/> by maintaining editable XML files in <see cref="AppPaths.UserData"/>.
/// </summary>
public static class LocManager
{
    internal const bool IsLogEnabled = true;

    /// <summary>Language selector value that follows the operating system display language.</summary>
    public const string SystemLanguage = "system";

    private const string EnglishResource = "MyCoolHarness.MainProject.Localization.lang.en.xml";

    /// <summary>Raised after the active language changes so open views can re-render.</summary>
    public static event Action? LanguageChanged;

    /// <summary>Gets the currently applied two-letter language code.</summary>
    public static string Current { get; private set; } = "tr";

    private static string Folder => AppPaths.UserData;

    /// <summary>Lists available language files discovered inside <see cref="AppPaths.UserData"/>.</summary>
    public static (string Code, string Name)[] Available
    {
        get
        {
            try
            {
                if (!Directory.Exists(Folder))
                {
                    return [("tr", "Türkçe")];
                }

                (string Code, string Name)[] found = Directory.GetFiles(Folder, "lang.*.xml")
                    .Select(ReadLanguageMetadata)
                    .OrderBy(item => item.Name, StringComparer.CurrentCulture)
                    .ToArray();

                return found.Length > 0 ? found : [("tr", "Türkçe")];
            }
            catch (Exception ex)
            {
                LocalizationLog.Error("Could not list available languages", ex);
                return [("tr", "Türkçe")];
            }
        }
    }

    /// <summary>Prepares shipped language XML files and applies the configured language.</summary>
    /// <param name="configuredLanguage">Configured language code or <see cref="SystemLanguage"/>.</param>
    public static void Init(string configuredLanguage)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            string currentVersion = AppPaths.PayloadVersion;
            RefreshShippedFile(PathFor("tr"), currentVersion, () => WriteXml(PathFor("tr"), "Türkçe", currentVersion));
            RefreshShippedFile(PathFor("en"), currentVersion, () => ExtractEnglish(currentVersion));
        }
        catch (Exception ex)
        {
            LocalizationLog.Error("Preparing language files failed", ex);
        }

        Apply(configuredLanguage);
    }

    /// <summary>Loads the target language file into <see cref="Strings"/> and notifies listeners.</summary>
    /// <param name="configuredLanguage">Configured language code or <see cref="SystemLanguage"/>.</param>
    public static void Apply(string configuredLanguage)
    {
        string language = Resolve(configuredLanguage);

        try
        {
            string path = PathFor(language);
            if (File.Exists(path))
            {
                ReadInto(path);
            }
            else if (language != "tr")
            {
                LocalizationLog.App($"Language file not found: {path}; keeping Turkish defaults.");
                language = "tr";
            }

            Current = language;
            CultureInfo culture = new(language);
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentCulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;
        }
        catch (Exception ex)
        {
            LocalizationLog.Error($"Applying language '{language}' failed", ex);
        }

        try
        {
            LanguageChanged?.Invoke();
        }
        catch (Exception ex)
        {
            LocalizationLog.Error("A LanguageChanged handler threw", ex);
        }
    }

    /// <summary>Resolves <see cref="SystemLanguage"/> to a concrete language code using the OS display culture.</summary>
    /// <param name="configuredLanguage">Configured language selection.</param>
    /// <returns>Concrete two-letter language code.</returns>
    public static string Resolve(string configuredLanguage)
    {
        string configured = (configuredLanguage ?? string.Empty).Trim().ToLowerInvariant();
        if (configured.Length > 0 && configured != SystemLanguage)
        {
            return configured;
        }

        try
        {
            string system = CultureInfo.InstalledUICulture.TwoLetterISOLanguageName.ToLowerInvariant();
            if (File.Exists(PathFor(system)) || system is "tr" or "en")
            {
                return system;
            }
        }
        catch (Exception ex)
        {
            LocalizationLog.Error("Could not read the Windows display language", ex);
        }

        return "en";
    }

    private static (string Code, string Name) ReadLanguageMetadata(string file)
    {
        string[] parts = Path.GetFileName(file).Split('.');
        string code = parts.Length > 1 ? parts[1] : "??";
        string name = code.ToUpperInvariant();

        try
        {
            XDocument doc = XDocument.Load(file);
            string? languageName = doc.Root?.Element("LanguageName")?.Value;
            if (!string.IsNullOrWhiteSpace(languageName))
            {
                name = languageName;
            }
        }
        catch (Exception ex)
        {
            LocalizationLog.App($"Could not read language name from {Path.GetFileName(file)}: {ex.GetType().Name}");
        }

        return (code, name);
    }

    private static FieldInfo[] StringFields() => typeof(Strings)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(f => f.FieldType == typeof(string))
        .ToArray();

    private static string PathFor(string language) => Path.Combine(Folder, $"lang.{language}.xml");

    private static void RefreshShippedFile(string path, string currentVersion, Action write)
    {
        try
        {
            if (!File.Exists(path))
            {
                write();
                return;
            }

            string? stamped = ReadVersion(path);
            if (stamped == currentVersion && !IsMissingStringKeys(path))
            {
                return;
            }

            string backup = path + ".previous";
            File.Copy(path, backup, overwrite: true);
            LocalizationLog.App($"{Path.GetFileName(path)} was written by version {stamped ?? "unknown"}; refreshing and keeping backup as {Path.GetFileName(backup)}");
            write();
        }
        catch (Exception ex)
        {
            LocalizationLog.Error($"Could not refresh {Path.GetFileName(path)}", ex);
        }
    }

    private static bool IsMissingStringKeys(string path)
    {
        try
        {
            HashSet<string> present = XDocument.Load(path).Root?.Elements("s")
                .Select(static element => element.Attribute("name")?.Value)
                .OfType<string>()
                .Where(static name => name.Length > 0)
                .ToHashSet(StringComparer.Ordinal) ?? [];
            return StringFields().Any(field => !present.Contains(field.Name));
        }
        catch (Exception ex)
        {
            LocalizationLog.App($"Could not verify string keys in {Path.GetFileName(path)}: {ex.GetType().Name}");
            return true;
        }
    }

    private static string? ReadVersion(string path)
    {
        try
        {
            return XDocument.Load(path).Root?.Element("Version")?.Value;
        }
        catch (Exception ex)
        {
            LocalizationLog.App($"Could not read version stamp from {Path.GetFileName(path)}: {ex.GetType().Name}");
            return null;
        }
    }

    private static void WriteXml(string path, string languageName, string version)
    {
        try
        {
            XDocument doc = new(new XElement("strings",
                new XElement("LanguageName", languageName),
                new XElement("Version", version),
                StringFields().Select(f => new XElement("s",
                    new XAttribute("name", f.Name),
                    Escape((string?)f.GetValue(null) ?? string.Empty)))));

            File.WriteAllText(path, doc.ToString(), new UTF8Encoding(false));
            LocalizationLog.App($"Wrote language baseline {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            LocalizationLog.Error("Writing language baseline failed", ex);
        }
    }

    private static void ReadInto(string path)
    {
        try
        {
            XDocument doc = XDocument.Load(path);
            Dictionary<string, FieldInfo> map = StringFields().ToDictionary(f => f.Name, StringComparer.Ordinal);
            int count = 0;

            foreach (XElement element in doc.Root?.Elements("s") ?? [])
            {
                string? name = element.Attribute("name")?.Value;
                if (name is not null && map.TryGetValue(name, out FieldInfo? field))
                {
                    field.SetValue(null, Unescape(element.Value));
                    count++;
                }
            }

            LocalizationLog.App($"Loaded {count} localized string(s) from {Path.GetFileName(path)}");
        }
        catch (Exception ex)
        {
            LocalizationLog.Error($"Reading {Path.GetFileName(path)} failed", ex);
        }
    }

    private static void ExtractEnglish(string version)
    {
        string path = PathFor("en");
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(EnglishResource);
            if (stream is null)
            {
                LocalizationLog.App($"Embedded resource {EnglishResource} is missing; English is unavailable.");
                return;
            }

            XDocument doc = XDocument.Load(stream);
            doc.Root?.Element("Version")?.Remove();
            doc.Root?.AddFirst(new XElement("Version", version));
            doc.Save(path);
            LocalizationLog.App("Wrote lang.en.xml");
        }
        catch (Exception ex)
        {
            LocalizationLog.Error("Extracting lang.en.xml failed", ex);
        }
    }

    private static string Escape(string s) => s.Replace("\r\n", "\n").Replace("\n", "\\n");

    private static string Unescape(string s) => s.Replace("\\n", "\n");
}
