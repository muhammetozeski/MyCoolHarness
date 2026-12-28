using System.Globalization;
using System.Text.RegularExpressions;

namespace MyCoolHarness.MainProject.Infrastructure;

/// <summary>
/// Provides shared text-splitting and log-rotation helpers required by infrastructure services.
/// </summary>
internal static partial class HelperFunctions
{
    internal const bool IsLogEnabled = true;

    [GeneratedRegex("([A-Z0-9])")]
    private static partial Regex CamelCaseRegex();

    /// <summary>Splits a PascalCase or camelCase identifier into space-separated words.</summary>
    /// <param name="input">The identifier text to split.</param>
    /// <returns>A human-readable spaced string.</returns>
    public static string SplitCamelCase(string input) => CamelCaseRegex().Replace(input, " $1").Trim();

    /// <summary>Removes the oldest timestamped log files beyond the requested retention count.</summary>
    /// <param name="folderPath">Directory containing log files.</param>
    /// <param name="filesToKeep">Maximum number of matching timestamped files to retain.</param>
    /// <param name="prefix">Optional filename prefix stripped before parsing the timestamp.</param>
    public static void DeleteOldestFiles(string folderPath, int filesToKeep, string prefix = "")
    {
        if (!Directory.Exists(folderPath))
        {
            Log("[ERROR] [DirectoryNotFoundException] Log retention folder not found: " + folderPath, isRun: IsLogEnabled);
            return;
        }

        List<(string Path, DateTime Date)> datedFiles = [];
        foreach (string filePath in Directory.GetFiles(folderPath))
        {
            string name = Path.GetFileNameWithoutExtension(filePath);
            if (prefix.Length > 0 && name.Contains(prefix, StringComparison.Ordinal))
            {
                name = name.Remove(name.IndexOf(prefix, StringComparison.Ordinal), prefix.Length);
            }

            name = name.Trim();
            if (DateTime.TryParseExact(name, "yyyy.MM.dd HH.mm.ss.ff",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime fileDate))
            {
                datedFiles.Add((filePath, fileDate));
            }
        }

        List<(string Path, DateTime Date)> sortedFiles = datedFiles.OrderBy(static f => f.Date).ToList();
        int filesToDeleteCount = sortedFiles.Count - filesToKeep;
        if (filesToDeleteCount <= 0)
        {
            return;
        }

        for (int i = 0; i < filesToDeleteCount; i++)
        {
            File.Delete(sortedFiles[i].Path);
        }
    }
}
