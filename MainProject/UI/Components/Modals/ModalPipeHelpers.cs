using System.Globalization;

namespace MyCoolHarness.MainProject.UI.Components.Modals;

/// <summary>
/// Shared pipe-delimited list, numeric parsing, and compact button styling helpers used across studio modals.
/// </summary>
internal static class ModalPipeHelpers
{
    const char Delimiter = '|';

    /// <summary>Splits a pipe-delimited setting value into unique trimmed entries preserving order.</summary>
    /// <param name="raw">Raw pipe-delimited configuration string.</param>
    /// <returns>Ordered unique entries.</returns>
    public static List<string> SplitUnique(string? raw)
    {
        List<string> result = [];
        if (string.IsNullOrWhiteSpace(raw))
        {
            return result;
        }

        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string item in raw.Split(Delimiter, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (seen.Add(item))
            {
                result.Add(item);
            }
        }

        return result;
    }

    /// <summary>Creates a case-insensitive set from a pipe-delimited setting string.</summary>
    /// <param name="raw">Raw pipe-delimited configuration string.</param>
    /// <returns>Case-insensitive hash set of entries.</returns>
    public static HashSet<string> ParseSet(string? raw) => new(SplitUnique(raw), StringComparer.OrdinalIgnoreCase);

    /// <summary>Joins unique non-empty entries with the pipe delimiter.</summary>
    /// <param name="items">Entries to serialize.</param>
    /// <returns>Pipe-delimited configuration string.</returns>
    public static string Join(IEnumerable<string> items)
    {
        List<string> ordered = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string item in items)
        {
            string trimmed = item.Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed))
            {
                ordered.Add(trimmed);
            }
        }

        return string.Join(Delimiter, ordered);
    }

    /// <summary>Adds or removes a single entry inside a pipe-delimited setting string.</summary>
    /// <param name="raw">Current pipe-delimited configuration value.</param>
    /// <param name="entry">Entry to insert or remove.</param>
    /// <param name="include">True to include the entry; false to remove it.</param>
    /// <returns>Updated pipe-delimited value.</returns>
    public static string SetMembership(string? raw, string entry, bool include)
    {
        List<string> list = SplitUnique(raw);
        if (include)
        {
            if (!list.Any(item => string.Equals(item, entry, StringComparison.OrdinalIgnoreCase)))
            {
                list.Add(entry.Trim());
            }
        }
        else
        {
            list.RemoveAll(item => string.Equals(item, entry, StringComparison.OrdinalIgnoreCase));
        }

        return Join(list);
    }

    /// <summary>Parses a floating-point number accepting either invariant dot or comma decimal separators.</summary>
    /// <param name="raw">User-entered numeric text.</param>
    /// <param name="value">Parsed floating-point result when valid.</param>
    /// <returns>True when parsing succeeded; otherwise false.</returns>
    public static bool TryParseDoubleFlexible(string? raw, out double value)
    {
        string normalized = (raw ?? string.Empty).Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Parses a whole integer inside the specified inclusive bounds.</summary>
    /// <param name="raw">User-entered integer text.</param>
    /// <param name="min">Inclusive minimum allowed value.</param>
    /// <param name="max">Inclusive maximum allowed value.</param>
    /// <param name="value">Parsed clamped integer when valid.</param>
    /// <returns>True when parsing succeeded within range; otherwise false.</returns>
    public static bool TryParseIntInRange(string? raw, int min, int max, out int value)
    {
        if (int.TryParse((raw ?? string.Empty).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return value >= min && value <= max;
        }

        value = min;
        return false;
    }
}
