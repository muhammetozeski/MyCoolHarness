namespace MyCoolHarness.MainProject.Constants;

/// <summary>
/// Holds application identity, configuration format, encryption prefix, and ephemeral URI constants shared across the codebase.
/// </summary>
public static class AppConstants
{
    /// <summary>Controls whether diagnostic logs emitted from application constants consumers are written.</summary>
    internal const bool IsLogEnabled = true;

    /// <summary>Indicates whether the build targets end-user release packaging.</summary>
    public const bool PublishMode = false;

    /// <summary>Enables developer-only diagnostics and test utilities when set to true.</summary>
    public const bool TestBuild = false;

    /// <summary>Default minimum alpha channel threshold considered clickable on frameless surfaces.</summary>
    public const byte DefaultMinimumClickableAlpha = 255;

    /// <summary>Default Gemini 4 model identifier used when no custom model is configured.</summary>
    public const string DefaultModelId = "gemini-4-neon";

    /// <summary>Canonical short application identifier.</summary>
    public const string ApplicationName = "MyCoolHarness";

    /// <summary>Human-readable application display name.</summary>
    public const string AppNameHumanReadable = "My Cool Harness";

    /// <summary>Default title shown in native window chrome and diagnostic headers.</summary>
    public const string AppTitle = ApplicationName;

    /// <summary>Portable settings filename stored under the user data folder.</summary>
    public const string ConfigFileName = "config.txt";

    /// <summary>Prefix used for comment lines in the portable settings file.</summary>
    public const string CommentPrefix = "#";

    /// <summary>Separator between key and value tokens in the portable settings file.</summary>
    public const string KeyValueSeparator = "=";

    /// <summary>Default language setting value that tracks the operating system display language.</summary>
    public const string DefaultLanguage = "system";

    /// <summary>Ciphertext envelope prefix for payloads protected with Windows DPAPI.</summary>
    public const string SessionEncryptionPrefixDpapi = "MCH1:DPAPI:";

    /// <summary>Ciphertext envelope prefix for payloads protected with password-derived AES-GCM.</summary>
    public const string SessionEncryptionPrefixAesGcm = "MCH1:AESGCM:";

    /// <summary>In-memory URI prefix for ephemeral session attachments excluded from disk storage.</summary>
    public const string EphemeralAttachmentPrefix = "ephemeral://attachment/";

    /// <summary>In-memory URI prefix for ephemeral tool outputs excluded from disk storage.</summary>
    public const string EphemeralToolOutputPrefix = "ephemeral://tool-output/";

    /// <summary>In-memory URI prefix for ephemeral checkpoints excluded from disk storage.</summary>
    public const string EphemeralCheckpointPrefix = "ephemeral://checkpoint/";

    /// <summary>Full path of the running executable when available.</summary>
    public static readonly string ThisExePath = Environment.ProcessPath ?? AppContext.BaseDirectory;

    /// <summary>Directory containing the running executable or base application payload.</summary>
    public static readonly string ThisExeFolder = Path.GetDirectoryName(ThisExePath) ?? AppContext.BaseDirectory;
}
