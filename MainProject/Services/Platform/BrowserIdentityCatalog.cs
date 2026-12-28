using System.IO;
using System.Text;
using System.Text.Json;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Platform;

/// <summary>Stores desktop browser identity profiles and builds Chrome DevTools Protocol override payloads.</summary>
public static class BrowserIdentityCatalog
{
    const string DefaultAcceptLanguage = "en-US,en;q=0.9";
    const string ChromeMajorVersion = "145";
    const string ChromeFullVersion = "145.0.7632.0";
    const string EdgeFullVersion = "145.0.3800.0";
    const string NotABrandVersion = "99";
    const string NotABrandFullVersion = "99.0.0.0";

    /// <summary>Google Chrome desktop identity on Windows 11.</summary>
    public static readonly BrowserIdentityProfile ChromeWin11 = new(
        "ChromeWin11",
        "Google Chrome (Windows 11)",
        $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{ChromeMajorVersion}.0.0.0 Safari/537.36",
        "Win32",
        $$"""[{"brand":"Not:A-Brand","version":"{{NotABrandVersion}}"},{"brand":"Google Chrome","version":"{{ChromeMajorVersion}}"},{"brand":"Chromium","version":"{{ChromeMajorVersion}}"}]""");

    /// <summary>Microsoft Edge desktop identity on Windows 11.</summary>
    public static readonly BrowserIdentityProfile EdgeWin11 = new(
        "EdgeWin11",
        "Microsoft Edge (Windows 11)",
        $"Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{ChromeMajorVersion}.0.0.0 Safari/537.36 Edg/{ChromeMajorVersion}.0.0.0",
        "Win32",
        $$"""[{"brand":"Not:A-Brand","version":"{{NotABrandVersion}}"},{"brand":"Microsoft Edge","version":"{{ChromeMajorVersion}}"},{"brand":"Chromium","version":"{{ChromeMajorVersion}}"}]""");

    /// <summary>Google Chrome desktop identity on macOS.</summary>
    public static readonly BrowserIdentityProfile ChromeMac = new(
        "ChromeMac",
        "Google Chrome (macOS)",
        $"Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{ChromeMajorVersion}.0.0.0 Safari/537.36",
        "MacIntel",
        $$"""[{"brand":"Not:A-Brand","version":"{{NotABrandVersion}}"},{"brand":"Google Chrome","version":"{{ChromeMajorVersion}}"},{"brand":"Chromium","version":"{{ChromeMajorVersion}}"}]""");

    static readonly BrowserIdentityProfile[] AllProfiles = [ChromeWin11, EdgeWin11, ChromeMac];

    /// <summary>Returns all built-in desktop browser identity profiles.</summary>
    /// <returns>Read-only list containing <see cref="ChromeWin11"/>, <see cref="EdgeWin11"/>, and <see cref="ChromeMac"/>.</returns>
    public static IReadOnlyList<BrowserIdentityProfile> GetAll() => AllProfiles;

    /// <summary>Resolves a browser identity profile by identifier, falling back to <see cref="ChromeWin11"/>.</summary>
    /// <param name="id">Profile identifier matched case-insensitively.</param>
    /// <returns>Matching profile, or <see cref="ChromeWin11"/> when not found.</returns>
    public static BrowserIdentityProfile GetById(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return ChromeWin11;
        }

        foreach (BrowserIdentityProfile profile in AllProfiles)
        {
            if (string.Equals(profile.Id, id.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return profile;
            }
        }

        return ChromeWin11;
    }

    /// <summary>Serializes a CDP <c>Emulation.setUserAgentOverride</c> JSON payload matching <paramref name="profile"/>.</summary>
    /// <param name="profile">Browser identity profile to apply.</param>
    /// <returns>JSON parameters object for CDP <c>Emulation.setUserAgentOverride</c>.</returns>
    public static string BuildCdpOverrideJson(BrowserIdentityProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        bool isMac = string.Equals(profile.Platform, "MacIntel", StringComparison.OrdinalIgnoreCase);
        bool isEdge = profile.Id.Contains("Edge", StringComparison.OrdinalIgnoreCase) ||
            profile.UserAgent.Contains("Edg/", StringComparison.Ordinal);

        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("userAgent", profile.UserAgent);
            writer.WriteString("acceptLanguage", DefaultAcceptLanguage);
            writer.WriteString("platform", profile.Platform);
            WriteUserAgentMetadata(writer, profile.SecChUaJson, isMac, isEdge);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    static void WriteUserAgentMetadata(Utf8JsonWriter writer, string secChUaJson, bool isMac, bool isEdge)
    {
        if (string.IsNullOrWhiteSpace(secChUaJson))
        {
            return;
        }

        using JsonDocument doc = JsonDocument.Parse(secChUaJson);
        if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            writer.WritePropertyName("userAgentMetadata");
            doc.RootElement.WriteTo(writer);
            return;
        }

        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        writer.WritePropertyName("userAgentMetadata");
        writer.WriteStartObject();
        writer.WritePropertyName("brands");
        doc.RootElement.WriteTo(writer);

        writer.WritePropertyName("fullVersionList");
        writer.WriteStartArray();
        WriteFullVersionEntry(writer, "Not:A-Brand", NotABrandFullVersion);
        WriteFullVersionEntry(writer, isEdge ? "Microsoft Edge" : "Google Chrome", isEdge ? EdgeFullVersion : ChromeFullVersion);
        WriteFullVersionEntry(writer, "Chromium", ChromeFullVersion);
        writer.WriteEndArray();

        writer.WriteString("platform", isMac ? "macOS" : "Windows");
        writer.WriteString("platformVersion", isMac ? "15.2.0" : "19.0.0");
        writer.WriteString("architecture", isMac ? "arm" : "x86");
        writer.WriteString("model", string.Empty);
        writer.WriteBoolean("mobile", false);
        writer.WriteString("bitness", "64");
        writer.WriteBoolean("wow64", false);
        writer.WriteEndObject();
    }

    static void WriteFullVersionEntry(Utf8JsonWriter writer, string brand, string fullVersion)
    {
        writer.WriteStartObject();
        writer.WriteString("brand", brand);
        writer.WriteString("version", fullVersion);
        writer.WriteEndObject();
    }
}
