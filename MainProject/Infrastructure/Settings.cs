using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MyCoolHarness.MainProject.Infrastructure;

/// <summary>Holds formatting and file-path defaults consumed by <see cref="SettingsManager"/>.</summary>
internal static class SettingsManagerSettings
{
    public const string ConfigFileName = AppConstants.ConfigFileName;
    public const string CommentPrefix = AppConstants.CommentPrefix;
    public const string KeyValueSeparator = AppConstants.KeyValueSeparator;
    public static readonly string AppTitle = AppConstants.ApplicationName;
    public static readonly string ThisExeFolder = AppPaths.UserData;
    public static bool IsTurkish;
    public const string DescriptionFormatEnglish = "{0} expects {1}. Default: {2}.";
    public const string DescriptionFormatTurkish = "{0} için {1} girin. Varsayılan değer: {2}.";
    public const string ExampleFormatEnglish = " Example: {0}.";
    public const string ExampleFormatTurkish = " Örnek: {0}.";
    public const string OptionalDescriptionEnglish = " You may leave it blank.";
    public const string OptionalDescriptionTurkish = " Boş bırakabilirsiniz.";
}

/// <summary>Declares every persisted application setting. Field names become keys in config.txt automatically.</summary>
public static class Settings
{
    // General & Appearance
    /// <summary>Preferred UI language code or <c>system</c> to follow Windows.</summary>
    public static readonly Setting<string> Language = new(AppConstants.DefaultLanguage);
    /// <summary>Enables or disables diagnostic logging.</summary>
    public static readonly Setting<bool> EnableLogging = new(true);
    /// <summary>Selected color theme identifier.</summary>
    public static readonly Setting<string> ThemeName = new("StudioObsidian");
    /// <summary>Minimum alpha channel threshold (0-255) considered clickable on frameless surfaces.</summary>
    public static readonly Setting<byte> MinimumClickableAlpha = new(AppConstants.DefaultMinimumClickableAlpha);
    /// <summary>Serialized main window position and size bounds.</summary>
    public static readonly Setting<string> MainWindowBounds = new(string.Empty);
    /// <summary>Optional custom default working directory for sessions.</summary>
    public static readonly Setting<string> DefaultWorkingDirectory = new(string.Empty);
    /// <summary>Whether to display token estimates inside the system prompt preview.</summary>
    public static readonly Setting<bool> ShowSystemPromptPreviewTokens = new(true);

    // Multi AGENTS.md Rules
    /// <summary>Automatically discovers and loads workspace AGENTS.md files when enabled.</summary>
    public static readonly Setting<bool> AutoLoadWorkspaceAgentsMd = new(true);
    /// <summary>Pipe-delimited list of explicit rule file paths.</summary>
    public static readonly Setting<string> RuleFilePaths = new(string.Empty);
    /// <summary>Pipe-delimited list of rule file paths excluded from prompt injection.</summary>
    public static readonly Setting<string> DisabledRuleFilePaths = new(string.Empty);

    // Skill Catalog
    /// <summary>Pipe-delimited list of directories scanned for skill definitions.</summary>
    public static readonly Setting<string> SkillDirectories = new(string.Empty);
    /// <summary>Pipe-delimited list of directly registered skill file paths.</summary>
    public static readonly Setting<string> DirectSkillFilePaths = new(string.Empty);
    /// <summary>Pipe-delimited list of skill paths excluded from discovery.</summary>
    public static readonly Setting<string> ExcludedSkillPaths = new(string.Empty);

    // Providers
    /// <summary>Active inference provider identifier.</summary>
    public static readonly Setting<string> ActiveProviderId = new("AiStudioWeb");
    /// <summary>Active model identifier for the selected provider.</summary>
    public static readonly Setting<string> ActiveModelId = new(AppConstants.DefaultModelId);
    /// <summary>Optional custom system prompt appended to session instructions.</summary>
    public static readonly Setting<string> CustomSystemPrompt = new(string.Empty);
    /// <summary>Active reasoning/thinking budget level.</summary>
    public static readonly Setting<string> ActiveThinkingLevel = new("High");
    /// <summary>Browser identity profile emulated by the AI Studio WebView2 host.</summary>
    public static readonly Setting<string> AiStudioBrowserIdentity = new("ChromeWin11");
    /// <summary>Launches AI Studio automation in an InPrivate WebView2 profile when true.</summary>
    public static readonly Setting<bool> AiStudioInPrivate = new(false);
    /// <summary>Shows the AI Studio browser window by default when true.</summary>
    public static readonly Setting<bool> AiStudioShowWindowByDefault = new(false);
    /// <summary>DPAPI-encrypted Gemini API key stored locally.</summary>
    public static readonly Setting<string> GeminiApiKeyEncrypted = new(string.Empty);
    /// <summary>Optional custom base URL for Gemini API endpoints.</summary>
    public static readonly Setting<string> GeminiApiBaseUrl = new(string.Empty);
    /// <summary>Sampling temperature sent to compatible model providers.</summary>
    public static readonly Setting<double> Temperature = new(0.7);
    /// <summary>Maximum number of output tokens requested per model response.</summary>
    public static readonly Setting<int> MaxOutputTokens = new(65536);
    /// <summary>Path to the local llama-server executable.</summary>
    public static readonly Setting<string> LlamaServerExecutablePath = new(string.Empty);
    /// <summary>Localhost port used by the managed llama-server instance.</summary>
    public static readonly Setting<int> LlamaServerPort = new(11435);
    /// <summary>Directory scanned for local GGUF model files.</summary>
    public static readonly Setting<string> GgufModelsDirectory = new(string.Empty);
    /// <summary>Pipe-delimited list of directly added GGUF model file paths.</summary>
    public static readonly Setting<string> DirectGgufFilePaths = new(string.Empty);
    /// <summary>Optional path to a multimodal projector (mmproj) GGUF file.</summary>
    public static readonly Setting<string> LlamaMmprojPath = new(string.Empty);
    /// <summary>Context window size passed to llama-server.</summary>
    public static readonly Setting<int> LlamaContextLength = new(16384);
    /// <summary>GPU offload layer count or <c>auto</c> passed to llama-server.</summary>
    public static readonly Setting<string> LlamaGpuLayers = new("auto");
    /// <summary>Minimum prompt prefix token count required for KV cache reuse.</summary>
    public static readonly Setting<int> LlamaCacheReuseTokens = new(256);

    // Tools & Privacy
    /// <summary>Executes non-restricted tool calls automatically when true.</summary>
    public static readonly Setting<bool> AutoExecuteTools = new(true);
    /// <summary>Pipe-delimited list of tool names requiring user confirmation before execution.</summary>
    public static readonly Setting<string> ConfirmToolNames = new(string.Empty);
    /// <summary>Pipe-delimited list of disabled tool names.</summary>
    public static readonly Setting<string> DisabledToolNames = new(string.Empty);
    /// <summary>Session encryption mode (<c>WindowsDpapi</c> or <c>UserPassword</c>).</summary>
    public static readonly Setting<string> SessionEncryptionMode = new("WindowsDpapi");
    /// <summary>Maximum context token budget used for compaction heuristics.</summary>
    public static readonly Setting<int> MaxContextTokens = new(128000);
    /// <summary>Context utilization ratio (0-1) that triggers automatic compaction.</summary>
    public static readonly Setting<double> CompactionTriggerRatio = new(0.82);
}

/// <summary>Represents a single typed configuration entry exposed to editors and persistence.</summary>
public interface ISetting
{
    /// <summary>Gets the persisted configuration key name.</summary>
    string Key { get; }
    /// <summary>Gets the spaced human-readable version of <see cref="Key"/>.</summary>
    string KeyHumanReadable { get; }
    /// <summary>Gets the display label shown in settings editors.</summary>
    string DisplayName { get; }
    /// <summary>Gets the descriptive help text for this setting.</summary>
    string Description { get; }
    /// <summary>Gets an example input value for this setting.</summary>
    string? ValueExample { get; }
    /// <summary>Gets whether blank or null values are accepted.</summary>
    bool IsOptional { get; }
    /// <summary>Gets the underlying CLR value type.</summary>
    Type ValueType { get; }
    /// <summary>Gets or sets the boxed current setting value.</summary>
    object? Value { get; set; }
    /// <summary>Gets the boxed default setting value.</summary>
    object? DefaultValue { get; }
    /// <summary>Gets whether the current value equals the default value.</summary>
    bool IsDefault { get; }
    /// <summary>Attempts to parse and assign the setting from raw user text.</summary>
    /// <param name="text">Raw input text to parse.</param>
    /// <returns>True when parsing succeeded and the value was updated; otherwise false.</returns>
    bool TrySetFromText(string text);
    /// <summary>Parses a setting value or resets to default and throws <see cref="FormatException"/>.</summary>
    /// <param name="value">Text representation to parse.</param>
    void LoadFromStr(string value);
    /// <summary>Restores the current value back to its declared default.</summary>
    void ResetToDefault();
}

/// <summary>Internal initialization and serialization contract implemented by <see cref="Setting{T}"/>.</summary>
internal interface ISettingSetup
{
    string Key { get; }
    void InitializeKey(string key);
    void LoadFromStr(string value);
    bool TryLoadSerialized(string value);
    string Serialize();
}

/// <summary>Strongly typed setting container with validation, metadata generation, and invariant serialization.</summary>
/// <typeparam name="T">Setting value type.</typeparam>
public sealed class Setting<T> : ISetting, ISettingSetup
{
    private static readonly Type ParsedType = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
    private static readonly TypeConverter Converter = TypeDescriptor.GetConverter(ParsedType);
    private static readonly bool CanReadText = Converter.CanConvertFrom(typeof(string));
    private static readonly bool CanWriteText = Converter.CanConvertTo(typeof(string));
    private static readonly bool AllowsNull = !typeof(T).IsValueType || Nullable.GetUnderlyingType(typeof(T)) != null;
    private static readonly string TypeName = SettingsManager.SplitPascalCase(ParsedType.Name);
    private static readonly InterfaceMapping? ParsableMap = ParsedType.GetInterfaces().FirstOrDefault(contract =>
        contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IParsable<>)
        && contract.GetGenericArguments()[0] == ParsedType) is { } contract ? ParsedType.GetInterfaceMap(contract) : null;
    private static readonly MethodInfo? ParseMethod = ParsableMap is { } map
        ? map.TargetMethods[Array.FindIndex(map.InterfaceMethods, method => method.Name == "Parse")] : null;
    private readonly string? _displayName;
    private readonly string? _valueExample;
    private readonly string? _description;

    /// <summary>Creates a new typed setting definition.</summary>
    /// <param name="defaultValue">Initial value and fallback when persisted text is invalid.</param>
    /// <param name="description">Optional explanation; synthesized from metadata when omitted.</param>
    /// <param name="displayName">Optional label; derived from the field name when omitted.</param>
    /// <param name="valueExample">Optional example string; defaults to the default value.</param>
    /// <param name="isOptional">Whether blank or null text input is accepted.</param>
    public Setting(T defaultValue, string? description = null, string? displayName = null, string? valueExample = null, bool isOptional = true)
    {
        Value = defaultValue;
        DefaultValue = defaultValue;
        _description = description;
        _displayName = string.IsNullOrWhiteSpace(displayName) ? null : displayName;
        _valueExample = valueExample;
        IsOptional = isOptional;
    }

    /// <inheritdoc />
    public string Key { get; private set; } = string.Empty;

    /// <inheritdoc />
    public string KeyHumanReadable { get; private set; } = string.Empty;

    /// <inheritdoc />
    public string DisplayName => _displayName ?? KeyHumanReadable;

    /// <inheritdoc />
    public string Description
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(_description)) return _description;
            bool turkish = SettingsManagerSettings.IsTurkish;
            string? defaultText = DefaultValue?.ToString();
            string defaultDescription = defaultText == null ? (turkish ? "belirtilmemiş" : "not set")
                : defaultText.Length == 0 ? (turkish ? "boş metin" : "empty text")
                : DefaultValue is string ? $"\"{defaultText}\"" : defaultText;
            string description = string.Format(CultureInfo.CurrentCulture, turkish ? SettingsManagerSettings.DescriptionFormatTurkish : SettingsManagerSettings.DescriptionFormatEnglish, DisplayName, TypeName, defaultDescription);
            if (!string.IsNullOrWhiteSpace(ValueExample) && ValueExample != defaultText)
                description += string.Format(CultureInfo.CurrentCulture, turkish ? SettingsManagerSettings.ExampleFormatTurkish : SettingsManagerSettings.ExampleFormatEnglish, ValueExample);
            if (IsOptional && AllowsNull)
                description += turkish ? SettingsManagerSettings.OptionalDescriptionTurkish : SettingsManagerSettings.OptionalDescriptionEnglish;
            return description;
        }
    }

    /// <inheritdoc />
    public string? ValueExample => !string.IsNullOrWhiteSpace(_valueExample) ? _valueExample : DefaultValue?.ToString();

    /// <inheritdoc />
    public bool IsOptional { get; }

    /// <inheritdoc />
    public Type ValueType => typeof(T);

    /// <summary>Current strongly typed setting value.</summary>
    public T Value;

    /// <summary>Declared default setting value.</summary>
    public readonly T DefaultValue;

    /// <inheritdoc />
    public bool IsDefault => EqualityComparer<T>.Default.Equals(Value, DefaultValue);

    object? ISetting.Value { get => Value; set => Value = (T)value!; }
    object? ISetting.DefaultValue => DefaultValue;

    void ISettingSetup.InitializeKey(string key)
    {
        if (!string.IsNullOrEmpty(Key))
            throw new InvalidOperationException($"Key is already initialized to '{Key}'.");
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        Key = key;
        KeyHumanReadable = SettingsManager.SplitPascalCase(key);
    }

    /// <inheritdoc />
    public bool TrySetFromText(string text)
    {
        if (!TryParse(text, encoded: false, out T parsed)) return false;
        Value = parsed;
        return true;
    }

    /// <inheritdoc />
    public void LoadFromStr(string value)
    {
        if (TrySetFromText(value)) return;
        ResetToDefault();
        throw new FormatException($"Invalid {typeof(T).Name} for '{Key}': '{value}'. Using the default.");
    }

    /// <inheritdoc />
    public void ResetToDefault() => Value = DefaultValue;

    bool ISettingSetup.TryLoadSerialized(string text)
    {
        if (!TryParse(text, encoded: true, out T parsed)) return false;
        Value = parsed;
        return true;
    }

    private bool TryParse(string text, bool encoded, out T parsed)
    {
        parsed = default!;
        Type type = ParsedType;
        if (!IsOptional && string.IsNullOrWhiteSpace(text)) return false;

        try
        {
            object? value;
            if (type == typeof(string))
            {
                value = encoded && text == "null" ? null
                    : encoded && text.StartsWith('"') ? JsonSerializer.Deserialize<string>(text) : text;
                if (!IsOptional && string.IsNullOrWhiteSpace((string?)value)) return false;
            }
            else if (text == "null" || string.IsNullOrWhiteSpace(text))
            {
                if (!IsOptional || !AllowsNull) return false;
                value = null;
            }
            else
            {
                if (type == typeof(bool) && Int128.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out Int128 number))
                    text = (number != 0).ToString();
                if (type.IsEnum)
                    text = Regex.Replace(text, @"\s+", string.Empty);
                value = type == typeof(DateTime) ? DateTime.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                    : CanReadText ? Converter.ConvertFromInvariantString(text)
                    : ParseMethod != null ? ParseMethod.Invoke(null, [text, CultureInfo.InvariantCulture])
                    : throw new NotSupportedException($"Type {type.Name} needs a TypeConverter or IParsable implementation.");
            }

            parsed = (T)value!;
            return true;
        }
        catch
        {
            return false;
        }
    }

    string ISettingSetup.Serialize()
    {
        if (Value is null) return "null";
        if (Value is string text)
        {
            return text == "null" || text.StartsWith('"') || text != text.Trim()
                || text.Contains('\r') || text.Contains('\n')
                ? JsonSerializer.Serialize(text) : text;
        }
        if (Value is DateTime dateTime) return dateTime.ToString("O", CultureInfo.InvariantCulture);
        if (Value is DateTimeOffset offset) return offset.ToString("O", CultureInfo.InvariantCulture);
        return CanWriteText ? Converter.ConvertToInvariantString(Value) ?? string.Empty
            : Value is IFormattable formatted ? formatted.ToString(null, CultureInfo.InvariantCulture) : Value.ToString() ?? string.Empty;
    }

    /// <summary>Implicitly reads the current setting value.</summary>
    /// <param name="setting">Setting instance to unwrap.</param>
    public static implicit operator T(Setting<T> setting) => setting.Value;
}

/// <summary>Loads, validates, persists, and broadcasts updates for all fields declared on <see cref="Settings"/>.</summary>
public static class SettingsManager
{
    /// <summary>Gets the default portable configuration path.</summary>
    public static string ConfigPath => AppPaths.ConfigFilePath;

    /// <summary>Raised after <see cref="SaveSettings"/> completes a successful atomic write.</summary>
    public static event Action? SettingsSaved;

    private static readonly object FileLock = new();
    private static readonly Dictionary<string, ISettingSetup> SettingSetups = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, ISetting> SettingsMap = new(StringComparer.Ordinal);

    static SettingsManager()
    {
        foreach (FieldInfo field in typeof(Settings).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not ISettingSetup setup) continue;
            setup.InitializeKey(field.Name);
            SettingSetups.Add(field.Name, setup);
            if (setup is ISetting setting) SettingsMap.Add(field.Name, setting);
        }
    }

    /// <summary>Returns all registered settings in declaration order.</summary>
    /// <returns>Array of setting descriptors.</returns>
    public static ISetting[] GetAllSettings() => [.. SettingsMap.Values];

    /// <summary>Loads settings from disk, creating the file with defaults when missing.</summary>
    /// <param name="filePath">Optional explicit configuration path.</param>
    /// <param name="isTurkish">Whether generated setting descriptions use Turkish.</param>
    public static void LoadSettings(string? filePath = null, bool isTurkish = false)
    {
        lock (FileLock)
        {
            SettingsManagerSettings.IsTurkish = isTurkish;
            string path = Path.GetFullPath(filePath ?? ConfigPath);
            if (!File.Exists(path)) { SaveSettings(path); return; }
            string[] lines = File.ReadAllLines(path);
            foreach (ISetting setting in SettingsMap.Values) setting.ResetToDefault();

            List<string> errors = [];
            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith(SettingsManagerSettings.CommentPrefix, StringComparison.Ordinal)) continue;
                int separator = line.IndexOf(SettingsManagerSettings.KeyValueSeparator, StringComparison.Ordinal);
                if (separator < 0)
                {
                    errors.Add($"Invalid settings line: '{line}'.");
                    continue;
                }

                string key = line[..separator].Trim();
                if (!SettingsMap.TryGetValue(key, out ISetting? setting)) continue;
                string text = line[(separator + SettingsManagerSettings.KeyValueSeparator.Length)..].Trim();
                if (SettingSetups[key].TryLoadSerialized(text)) continue;
                setting.ResetToDefault();
                errors.Add($"Invalid {setting.ValueType.Name} for '{key}': '{text}'. Using the default.");
            }

            if (errors.Count > 0) throw new FormatException(string.Join(Environment.NewLine, errors));
        }
    }

    /// <summary>Atomically writes all settings to disk and raises <see cref="SettingsSaved"/> after success.</summary>
    /// <param name="filePath">Optional explicit configuration path.</param>
    public static void SaveSettings(string? filePath = null)
    {
        lock (FileLock)
        {
            string path = Path.GetFullPath(filePath ?? ConfigPath);
            var content = new StringBuilder($"{SettingsManagerSettings.CommentPrefix} {SettingsManagerSettings.AppTitle} Configuration{Environment.NewLine}");
            foreach (ISettingSetup setting in SettingSetups.Values)
                content.AppendLine($"{setting.Key} {SettingsManagerSettings.KeyValueSeparator} {setting.Serialize()}");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, content.ToString(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tempPath, path, null);
                else File.Move(tempPath, path);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }

        SettingsSaved?.Invoke();
    }

    /// <summary>Attempts to parse and assign a string value to the specified setting.</summary>
    /// <param name="setting">Target setting instance.</param>
    /// <param name="value">Raw text representation to parse.</param>
    /// <returns>True when the value was accepted and assigned; otherwise false.</returns>
    public static bool Apply(ISetting setting, string value) => setting.TrySetFromText(value);

    /// <summary>Resets all in-memory settings back to their declared defaults.</summary>
    public static void ResetAllToDefaults()
    {
        foreach (ISetting setting in SettingsMap.Values) setting.ResetToDefault();
    }

    internal static string SplitPascalCase(string text) => Regex.Replace(text, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])", " ");
}
