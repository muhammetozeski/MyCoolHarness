using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Platform;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Provides file search (preferring Everything CLI <c>es.exe</c>), text search, DuckDuckGo web search, and resilient HTTP page fetching.
/// </summary>
static partial class SearchAndWebTools
{
    const bool IsLogEnabled = true;
    const int DefaultMaxResults = 50;
    const int MaxSearchResults = 500;
    const int MaxTextScanFileBytes = 5 * 1024 * 1024;
    const int MaxWebBodyChars = 250_000;
    const string UserAgentValue = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/136.0.0.0 Safari/537.36";

    static readonly HashSet<string> IgnoredFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", ".git", "node_modules", ".vs"
    };

    static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".bin", ".zip", ".7z", ".gz", ".png", ".jpg", ".jpeg", ".webp",
        ".gif", ".ico", ".bmp", ".mp3", ".mp4", ".wav", ".pdf", ".ttf", ".otf", ".woff", ".woff2", ".gguf"
    };

    static readonly HttpClient WebClient = CreateHttpClient();

    [GeneratedRegex("""<a[^>]+class="[^"]*result__a[^"]*"[^>]+href="(?<href>[^"]+)"[^>]*>(?<title>.*?)</a>""", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DdgTitleRegex();

    [GeneratedRegex("""<a[^>]+class="[^"]*result__snippet[^"]*"[^>]*>(?<snippet>.*?)</a>|<div[^>]+class="[^"]*result__snippet[^"]*"[^>]*>(?<snippet>.*?)</div>""", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex DdgSnippetRegex();

    [GeneratedRegex("""<(script|style|noscript|svg)[^>]*>.*?</\1>|<!--.*?-->""", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex NoiseBlockRegex();

    [GeneratedRegex("""</?(br|p|div|li|tr|h[1-6]|section|article|header|footer|pre)\b[^>]*>""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BlockTagRegex();

    [GeneratedRegex("""<[^>]+>""", RegexOptions.CultureInvariant)]
    private static partial Regex AnyTagRegex();

    [GeneratedRegex("""[ \t]+""", RegexOptions.CultureInvariant)]
    private static partial Regex HorizontalWhitespaceRegex();

    [GeneratedRegex("""\n{3,}""", RegexOptions.CultureInvariant)]
    private static partial Regex ExtraNewlinesRegex();

    /// <summary>Searches for files using <c>es.exe</c> when available on <c>PATH</c>, falling back to recursive .NET traversal.</summary>
    public static async Task<ToolExecutionResult> SearchFilesAsync(string query, string? directory, int maxResults, ToolExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new ToolExecutionResult(false, string.Empty, "Empty query", ErrorMessage: "query must not be empty.");
        }

        string rootInput = string.IsNullOrWhiteSpace(directory) ? context.WorkingDirectory : directory;
        if (!FileSystemTools.TryResolvePath(rootInput, context.WorkingDirectory, out string rootDir, out string? pathError) || !Directory.Exists(rootDir))
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid directory", ErrorMessage: pathError ?? $"Directory not found: {rootInput}");
        }

        int limit = Math.Clamp(maxResults <= 0 ? DefaultMaxResults : maxResults, 1, MaxSearchResults);
        string? esPath = FindExecutableOnPath("es.exe");
        List<string>? matches = esPath is not null
            ? await TrySearchWithEverythingAsync(esPath, query, rootDir, limit, context.CancellationToken).ConfigureAwait(false)
            : null;
        string engine = matches is not null ? "es.exe" : ".NET scan";
        matches ??= SearchFilesDotNet(query, rootDir, limit, context.CancellationToken);

        string output = matches.Count == 0
            ? $"[{engine}] No files matched '{query}' under '{rootDir}'."
            : $"[{engine}] Found {matches.Count} match(es) for '{query}':\n{string.Join(Environment.NewLine, matches)}";
        return new ToolExecutionResult(true, output, $"Found {matches.Count} file(s) ({engine})", AffectedPath: rootDir);
    }

    /// <summary>Searches file contents using plain text or regex matching while skipping build artifacts and binary files.</summary>
    public static Task<ToolExecutionResult> SearchTextAsync(
        string pattern,
        string? directory,
        string? fileFilter,
        bool isRegex,
        bool caseSensitive,
        int maxResults,
        ToolExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Empty pattern", ErrorMessage: "pattern must not be empty."));
        }

        string rootInput = string.IsNullOrWhiteSpace(directory) ? context.WorkingDirectory : directory;
        if (!FileSystemTools.TryResolvePath(rootInput, context.WorkingDirectory, out string rootDir, out string? pathError) || !Directory.Exists(rootDir))
        {
            return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Invalid directory", ErrorMessage: pathError ?? $"Directory not found: {rootInput}"));
        }

        Regex? regex = null;
        if (isRegex)
        {
            try
            {
                RegexOptions options = RegexOptions.CultureInvariant | (caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
                regex = new Regex(pattern, options, TimeSpan.FromSeconds(2));
            }
            catch (ArgumentException ex)
            {
                return Task.FromResult(new ToolExecutionResult(false, string.Empty, "Invalid regex", ErrorMessage: ex.Message));
            }
        }

        int limit = Math.Clamp(maxResults <= 0 ? DefaultMaxResults : maxResults, 1, MaxSearchResults);
        string searchPattern = string.IsNullOrWhiteSpace(fileFilter) ? "*" : fileFilter;
        StringComparison comparison = caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        List<string> hits = [];
        ScanTextMatches(rootDir, rootDir, searchPattern, pattern, regex, comparison, limit, hits, context.CancellationToken);

        string output = hits.Count == 0
            ? $"No matches for '{pattern}' under '{rootDir}'."
            : $"Found {hits.Count} match(es):\n{string.Join(Environment.NewLine, hits)}";
        return Task.FromResult(new ToolExecutionResult(true, output, $"Found {hits.Count} text match(es)", AffectedPath: rootDir));
    }

    /// <summary>Queries DuckDuckGo HTML search results using Polly resilience and parses clean title, URL, and snippet entries.</summary>
    public static async Task<ToolExecutionResult> WebSearchAsync(string query, int maxResults, ToolExecutionContext context)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return new ToolExecutionResult(false, string.Empty, "Empty search query", ErrorMessage: "query must not be empty.");
        }

        int limit = Math.Clamp(maxResults <= 0 ? 10 : maxResults, 1, 25);
        string requestUrl = $"https://html.duckduckgo.com/html/?q={Uri.EscapeDataString(query.Trim())}";
        string html = await FetchStringResilientlyAsync(requestUrl, context.CancellationToken).ConfigureAwait(false);
        List<string> results = ParseDuckDuckGoResults(html, limit);
        Log($"[SearchAndWebTools] WebSearch '{query}' returned {results.Count} result(s).", isRun: IsLogEnabled);

        string output = results.Count == 0
            ? $"No web results parsed for '{query}'."
            : $"Web search results for '{query}':\n\n{string.Join("\n\n", results)}";
        return new ToolExecutionResult(true, output, $"WebSearch: {results.Count} result(s)");
    }

    /// <summary>Fetches an HTTP or HTTPS URL using Polly resilience and returns cleaned readable text or raw HTML.</summary>
    public static async Task<ToolExecutionResult> FetchWebAsync(string url, bool rawHtml, ToolExecutionContext context)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return new ToolExecutionResult(false, string.Empty, "Invalid URL", ErrorMessage: "Only absolute http:// and https:// URLs are allowed.");
        }

        string body = await FetchStringResilientlyAsync(uri.AbsoluteUri, context.CancellationToken).ConfigureAwait(false);
        string content = rawHtml ? body : StripHtmlToText(body);
        if (content.Length > MaxWebBodyChars)
        {
            content = content[..MaxWebBodyChars];
        }

        return new ToolExecutionResult(true, $"[URL: {uri.AbsoluteUri}; chars={content.Length}]\n\n{content}", $"Fetched {uri.Host} ({content.Length} chars)", AffectedPath: uri.AbsoluteUri);
    }

    static async Task<string> FetchStringResilientlyAsync(string url, CancellationToken cancellationToken) =>
        await Resilience.ExecuteResilientlyAsync(
            async token =>
            {
                using HttpRequestMessage request = new(HttpMethod.Get, url);
                using HttpResponseMessage response = await WebClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token)
                    .WaitAsync(token)
                    .ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(token).WaitAsync(token).ConfigureAwait(false);
            },
            static exception => exception is HttpRequestException or TimeoutException,
            cancellationToken,
            retryCount: 2,
            attemptTimeout: TimeSpan.FromSeconds(15),
            totalTimeout: TimeSpan.FromSeconds(45),
            operationName: "WebFetch").ConfigureAwait(false);

    static async Task<List<string>?> TrySearchWithEverythingAsync(string esPath, string query, string rootDir, int limit, CancellationToken cancellationToken)
    {
        try
        {
            ProcessStartInfo startInfo = new()
            {
                FileName = esPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            startInfo.ArgumentList.Add("-n");
            startInfo.ArgumentList.Add(limit.ToString());
            startInfo.ArgumentList.Add("-path");
            startInfo.ArgumentList.Add(rootDir);
            startInfo.ArgumentList.Add(query);

            using Process? process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            DesktopWindowBridge.RegisterChildProcess(process.Id);
            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            string stdout = await process.StandardOutput.ReadToEndAsync(timeoutCts.Token).WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeoutCts.Token).WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            if (process.ExitCode != 0)
            {
                return null;
            }

            return [.. stdout.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
        }
        catch
        {
            return null;
        }
    }

    static List<string> SearchFilesDotNet(string query, string rootDir, int limit, CancellationToken cancellationToken)
    {
        bool isWildcard = query.Contains('*') || query.Contains('?');
        Regex? wildcardRegex = isWildcard
            ? new Regex("^" + Regex.Escape(query).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            : null;
        List<string> matches = [];
        Stack<string> pending = new();
        pending.Push(rootDir);

        while (pending.Count > 0 && matches.Count < limit)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string current = pending.Pop();
            try
            {
                foreach (string subDir in Directory.EnumerateDirectories(current))
                {
                    if (!IgnoredFolders.Contains(Path.GetFileName(subDir)))
                    {
                        pending.Push(subDir);
                    }
                }

                foreach (string file in Directory.EnumerateFiles(current))
                {
                    string fileName = Path.GetFileName(file);
                    bool matched = wildcardRegex is not null
                        ? wildcardRegex.IsMatch(fileName)
                        : fileName.Contains(query, StringComparison.OrdinalIgnoreCase);
                    if (matched)
                    {
                        matches.Add(file);
                        if (matches.Count >= limit)
                        {
                            return matches;
                        }
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
                // Skip restricted subdirectories without aborting the search.
            }
        }

        return matches;
    }

    static void ScanTextMatches(
        string rootDir,
        string currentDir,
        string fileFilter,
        string pattern,
        Regex? regex,
        StringComparison comparison,
        int limit,
        List<string> hits,
        CancellationToken cancellationToken)
    {
        if (hits.Count >= limit)
        {
            return;
        }

        IEnumerable<string> files;
        try
        {
            files = Directory.EnumerateFiles(currentDir, fileFilter);
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }

        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (hits.Count >= limit)
            {
                return;
            }

            if (ShouldSkipFile(file))
            {
                continue;
            }

            string relative = Path.GetRelativePath(rootDir, file).Replace('\\', '/');
            int lineNumber = 0;
            foreach (string line in File.ReadLines(file))
            {
                lineNumber++;
                bool matched = regex is not null ? IsRegexMatch(regex, line) : line.Contains(pattern, comparison);
                if (!matched)
                {
                    continue;
                }

                string trimmed = line.Trim();
                hits.Add($"{relative}:{lineNumber}: {(trimmed.Length > 240 ? trimmed[..240] + "..." : trimmed)}");
                if (hits.Count >= limit)
                {
                    return;
                }
            }
        }

        try
        {
            foreach (string subDir in Directory.EnumerateDirectories(currentDir))
            {
                if (!IgnoredFolders.Contains(Path.GetFileName(subDir)))
                {
                    ScanTextMatches(rootDir, subDir, fileFilter, pattern, regex, comparison, limit, hits, cancellationToken);
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            // Skip restricted subdirectories.
        }
    }

    static bool ShouldSkipFile(string path)
    {
        if (BinaryExtensions.Contains(Path.GetExtension(path)))
        {
            return true;
        }

        FileInfo info = new(path);
        if (!info.Exists || info.Length > MaxTextScanFileBytes)
        {
            return true;
        }

        byte[] probe = new byte[Math.Min(4096, (int)info.Length)];
        using FileStream stream = File.OpenRead(path);
        int read = stream.Read(probe, 0, probe.Length);
        return probe.AsSpan(0, read).Contains((byte)0);
    }

    static bool IsRegexMatch(Regex regex, string line)
    {
        try
        {
            return regex.IsMatch(line);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    static List<string> ParseDuckDuckGoResults(string html, int limit)
    {
        MatchCollection titleMatches = DdgTitleRegex().Matches(html);
        MatchCollection snippetMatches = DdgSnippetRegex().Matches(html);
        List<string> results = [];

        int count = Math.Min(limit, titleMatches.Count);
        for (int index = 0; index < count; index++)
        {
            string rawHref = WebUtility.HtmlDecode(titleMatches[index].Groups["href"].Value);
            string resolvedUrl = UnwrapDuckDuckGoUrl(rawHref);
            string title = StripHtmlToText(titleMatches[index].Groups["title"].Value);
            string snippet = index < snippetMatches.Count
                ? StripHtmlToText(snippetMatches[index].Groups["snippet"].Value)
                : string.Empty;
            results.Add($"{index + 1}. {title}\n   {resolvedUrl}" + (snippet.Length > 0 ? $"\n   {snippet}" : string.Empty));
        }

        return results;
    }

    static string UnwrapDuckDuckGoUrl(string href)
    {
        if (Uri.TryCreate(href.StartsWith("//", StringComparison.Ordinal) ? "https:" + href : href, UriKind.Absolute, out Uri? uri) &&
            uri.Query.Contains("uddg=", StringComparison.OrdinalIgnoreCase))
        {
            foreach (string part in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.StartsWith("uddg=", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(part[5..]);
                }
            }
        }

        return href;
    }

    static string StripHtmlToText(string html)
    {
        string text = NoiseBlockRegex().Replace(html, string.Empty);
        text = BlockTagRegex().Replace(text, "\n");
        text = AnyTagRegex().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = HorizontalWhitespaceRegex().Replace(text, " ");
        text = text.Replace(" \n", "\n", StringComparison.Ordinal).Replace("\n ", "\n", StringComparison.Ordinal);
        return ExtraNewlinesRegex().Replace(text, "\n\n").Trim();
    }

    static string? FindExecutableOnPath(string fileName)
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        foreach (string folder in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = Path.Combine(folder, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    static HttpClient CreateHttpClient()
    {
        HttpClient client = new() { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgentValue);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        return client;
    }
}
