using System.Text.Json;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Tools;

/// <summary>
/// Publishes canonical JSON Schema definitions for all 16 built-in tools, enforces enable/confirmation policies,
/// dispatches tool invocations, and wraps oversized outputs through <see cref="ToolOutputGuard"/>.
/// </summary>
public sealed class ToolRegistry
{
    const bool IsLogEnabled = true;

    /// <summary>Shared singleton instance.</summary>
    public static readonly ToolRegistry Shared = new();

    static readonly IReadOnlyList<ToolDefinition> Catalog = BuildCatalog();
    static readonly Dictionary<string, ToolDefinition> CatalogMap = Catalog.ToDictionary(static tool => tool.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>Returns all 16 built-in tool definitions.</summary>
    /// <returns>Complete immutable list of registered tool definitions.</returns>
    public IReadOnlyList<ToolDefinition> GetAllTools() => Catalog;

    /// <summary>Returns all built-in tools except those listed in <see cref="Settings.DisabledToolNames"/>.</summary>
    /// <returns>Currently enabled tool definitions exposed to providers.</returns>
    public IReadOnlyList<ToolDefinition> GetEnabledTools()
    {
        HashSet<string> disabled = ParseToolSet(Settings.DisabledToolNames.Value);
        return disabled.Count == 0
            ? Catalog
            : Catalog.Where(tool => !disabled.Contains(tool.Name)).ToArray();
    }

    /// <summary>Looks up a tool definition by name (case-insensitive).</summary>
    /// <param name="toolName">Tool name to locate.</param>
    /// <returns>The matching definition, or null when unknown.</returns>
    public ToolDefinition? GetToolDefinition(string toolName) =>
        string.IsNullOrWhiteSpace(toolName) ? null : CatalogMap.GetValueOrDefault(toolName);

    /// <summary>Determines whether invoking <paramref name="toolName"/> requires explicit user approval.</summary>
    /// <param name="toolName">Tool identifier requested by the model.</param>
    /// <returns>True when auto-execution is off or the tool is listed in <see cref="Settings.ConfirmToolNames"/>.</returns>
    public bool RequiresConfirmation(string toolName)
    {
        if (!Settings.AutoExecuteTools.Value)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(toolName) && ParseToolSet(Settings.ConfirmToolNames.Value).Contains(toolName);
    }

    /// <summary>Executes the named tool, records elapsed duration, and applies <see cref="ToolOutputGuard"/> truncation.</summary>
    /// <param name="toolName">Name of one of the 16 registered tools.</param>
    /// <param name="argumentsJson">JSON object string containing tool arguments.</param>
    /// <param name="context">Active session context and cancellation token.</param>
    /// <returns>Tool execution result ready for transcript display and provider replay.</returns>
    public async Task<ToolExecutionResult> ExecuteToolAsync(string toolName, string argumentsJson, ToolExecutionContext context)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        if (string.IsNullOrWhiteSpace(toolName) || !CatalogMap.ContainsKey(toolName))
        {
            return new ToolExecutionResult(false, string.Empty, "Unknown tool", ErrorMessage: $"Tool '{toolName}' is not registered.");
        }

        if (ParseToolSet(Settings.DisabledToolNames.Value).Contains(toolName))
        {
            return new ToolExecutionResult(false, string.Empty, "Tool disabled", ErrorMessage: $"Tool '{toolName}' is disabled in settings.");
        }

        try
        {
            string rawJson = string.IsNullOrWhiteSpace(argumentsJson) ? "{}" : argumentsJson;
            using JsonDocument document = JsonDocument.Parse(rawJson);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ToolExecutionResult(false, string.Empty, "Invalid arguments", ErrorMessage: "Tool arguments must be a JSON object.");
            }

            ToolExecutionResult rawResult = await DispatchAsync(toolName, root, context).ConfigureAwait(false);
            (string displayOutput, string? fullOutputRef, _, bool isTruncated) =
                ToolOutputGuard.Shared.GuardOutput(context.SessionId, toolName, rawResult.Output, context.IsEphemeral);

            string summary = isTruncated && fullOutputRef is not null
                ? $"{rawResult.Summary} (truncated)"
                : rawResult.Summary;
            ToolExecutionResult finalResult = isTruncated ? rawResult with { Output = displayOutput, Summary = summary } : rawResult;
            stopwatch.Stop();
            Log($"[ToolRegistry] tool={toolName} succeeded={finalResult.Succeeded} elapsedMs={stopwatch.ElapsedMilliseconds} truncated={isTruncated}", isRun: IsLogEnabled);
            return finalResult;
        }
        catch (OperationCanceledException)
        {
            stopwatch.Stop();
            Log($"[ToolRegistry] tool={toolName} canceled elapsedMs={stopwatch.ElapsedMilliseconds}", LogLevel.Warning, isRun: IsLogEnabled);
            return new ToolExecutionResult(false, string.Empty, $"{toolName} canceled", ErrorMessage: "Tool execution was canceled.");
        }
        catch (JsonException ex)
        {
            stopwatch.Stop();
            Log($"[ToolRegistry] tool={toolName} invalid JSON: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return new ToolExecutionResult(false, string.Empty, "Invalid JSON arguments", ErrorMessage: ex.Message);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            Log($"[ToolRegistry] tool={toolName} failed elapsedMs={stopwatch.ElapsedMilliseconds}: {ex.Message}", LogLevel.Error, isRun: IsLogEnabled);
            return new ToolExecutionResult(false, string.Empty, $"{toolName} failed", ErrorMessage: ex.Message);
        }
    }

    static Task<ToolExecutionResult> DispatchAsync(string toolName, JsonElement args, ToolExecutionContext context) =>
        toolName.ToLowerInvariant() switch
        {
            "runpwsh" => ExecuteRunPwshAsync(args, context),
            "manageprocess" => ExecuteManageProcessAsync(args, context),
            "readfile" => FileSystemTools.ReadFileAsync(GetString(args, "path"), GetInt(args, "startLine"), GetInt(args, "endLine"), context),
            "writefile" => FileSystemTools.WriteFileAsync(GetString(args, "path"), GetString(args, "content"), context),
            "editfile" => FileSystemTools.EditFileAsync(GetString(args, "path"), GetString(args, "target"), GetString(args, "replacement"), GetBool(args, "replaceAll"), context),
            "editlines" => FileSystemTools.EditLinesAsync(GetString(args, "path"), GetInt(args, "startLine"), GetInt(args, "endLine"), GetString(args, "newContent"), context),
            "deletepath" => FileSystemTools.DeletePathAsync(GetString(args, "path"), context),
            "listdirectory" => FileSystemTools.ListDirectoryAsync(GetOptionalString(args, "path"), GetInt(args, "maxEntries"), GetBool(args, "recursive"), context),
            "searchfiles" => SearchAndWebTools.SearchFilesAsync(GetString(args, "query"), GetOptionalString(args, "directory"), GetInt(args, "maxResults"), context),
            "searchtext" => SearchAndWebTools.SearchTextAsync(GetString(args, "pattern"), GetOptionalString(args, "directory"), GetOptionalString(args, "fileFilter"), GetBool(args, "isRegex"), GetBool(args, "caseSensitive"), GetInt(args, "maxResults"), context),
            "getcodeoutline" => RoslynCodeTools.GetCodeOutlineAsync(GetString(args, "path"), context),
            "websearch" => SearchAndWebTools.WebSearchAsync(GetString(args, "query"), GetInt(args, "maxResults"), context),
            "fetchweb" => SearchAndWebTools.FetchWebAsync(GetString(args, "url"), GetBool(args, "rawHtml"), context),
            "capturescreen" => DesktopHelperTools.CaptureScreenAsync(),
            "clipboard" => DesktopHelperTools.ExecuteClipboardAsync(GetString(args, "action"), GetOptionalString(args, "text")),
            "readtooloutput" => Task.FromResult(ToolOutputGuard.Shared.ReadOutput(GetString(args, "outputRef"), GetInt(args, "offset"), GetInt(args, "length"))),
            _ => Task.FromResult(new ToolExecutionResult(false, string.Empty, "Unknown tool", ErrorMessage: $"Tool '{toolName}' is not registered."))
        };

    static Task<ToolExecutionResult> ExecuteRunPwshAsync(JsonElement args, ToolExecutionContext context)
    {
        string command = GetString(args, "command");
        string? explicitDirectory = GetOptionalString(args, "workingDirectory");
        bool forceDirectory = !string.IsNullOrWhiteSpace(explicitDirectory);
        string targetDirectory = string.IsNullOrWhiteSpace(explicitDirectory) ? context.WorkingDirectory : explicitDirectory;
        int timeoutSeconds = GetInt(args, "timeoutSeconds");
        return PwshSessionManager.Shared.ExecuteAsync(
            context.SessionId,
            command,
            targetDirectory,
            forceWorkingDirectory: forceDirectory,
            isEphemeral: context.IsEphemeral,
            timeoutSeconds: timeoutSeconds,
            cancellationToken: context.CancellationToken);
    }

    static async Task<ToolExecutionResult> ExecuteManageProcessAsync(JsonElement args, ToolExecutionContext context)
    {
        string action = GetString(args, "action").Trim().ToLowerInvariant();
        switch (action)
        {
            case "list":
            {
                IReadOnlyList<TrackedProcessInfo> processes = PwshSessionManager.Shared.GetTrackedProcesses();
                string body = processes.Count == 0
                    ? "No tracked processes are currently running."
                    : string.Join(Environment.NewLine, processes.Select(static p => $"PID={p.Pid} Kind={p.Kind} Running={p.IsRunning} Session={p.SessionId} Cmd={p.CommandPreview}"));
                return new ToolExecutionResult(true, body, $"Listed {processes.Count} process(es)");
            }
            case "kill":
            {
                int pid = GetInt(args, "pid");
                bool killed = await PwshSessionManager.Shared.KillProcessAsync(pid).ConfigureAwait(false);
                return killed
                    ? new ToolExecutionResult(true, $"Terminated process PID={pid}.", $"Killed PID {pid}")
                    : new ToolExecutionResult(false, string.Empty, $"Failed to kill PID {pid}", ErrorMessage: $"Process PID={pid} was not found or could not be terminated.");
            }
            case "terminate_session":
            {
                string targetSession = GetOptionalString(args, "sessionId") ?? context.SessionId;
                await PwshSessionManager.Shared.TerminateSessionAsync(targetSession).ConfigureAwait(false);
                return new ToolExecutionResult(true, $"Terminated shell session '{targetSession}'.", "Terminated pwsh session");
            }
            default:
                return new ToolExecutionResult(false, string.Empty, "Invalid ManageProcess action", ErrorMessage: "Use action: list, kill, or terminate_session.");
        }
    }

    static IReadOnlyList<ToolDefinition> BuildCatalog() =>
    [
        new("RunPwsh", "Shell", "Executes PowerShell commands in a persistent pwsh session that preserves cd and variables across calls.",
            [
                new("command", "string", "PowerShell script or command text to run."),
                new("workingDirectory", "string", "Optional directory to switch into explicitly via Set-Location.", IsRequired: false),
                new("timeoutSeconds", "integer", "Timeout budget in seconds (default 120, max 600).", IsRequired: false)
            ], IsDestructive: true),
        new("ManageProcess", "Shell", "Lists tracked harness shell processes, kills a PID, or terminates a session shell.",
            [
                new("action", "string", "Operation to perform.", EnumValues: ["list", "kill", "terminate_session"]),
                new("pid", "integer", "Target process ID when action is kill.", IsRequired: false),
                new("sessionId", "string", "Session identifier when action is terminate_session.", IsRequired: false)
            ], IsDestructive: true),
        new("ReadFile", "Files", "Reads a text file with 1-based line numbers and optional line range bounds.",
            [
                new("path", "string", "Absolute or workspace-relative file path."),
                new("startLine", "integer", "Optional 1-based start line (inclusive).", IsRequired: false),
                new("endLine", "integer", "Optional 1-based end line (inclusive).", IsRequired: false)
            ]),
        new("WriteFile", "Files", "Creates or overwrites a file atomically after taking a rollback checkpoint.",
            [
                new("path", "string", "Absolute or workspace-relative file path."),
                new("content", "string", "Complete text content to write.")
            ], IsDestructive: true),
        new("EditFile", "Files", "Replaces exact target text in a file after taking a rollback checkpoint.",
            [
                new("path", "string", "Absolute or workspace-relative file path."),
                new("target", "string", "Exact existing text to replace."),
                new("replacement", "string", "Replacement text."),
                new("replaceAll", "boolean", "Replace all occurrences instead of requiring a unique match.", IsRequired: false)
            ], IsDestructive: true),
        new("EditLines", "Files", "Replaces a 1-based inclusive line range in a file after taking a rollback checkpoint.",
            [
                new("path", "string", "Absolute or workspace-relative file path."),
                new("startLine", "integer", "1-based first line to replace."),
                new("endLine", "integer", "1-based last line to replace."),
                new("newContent", "string", "Replacement lines text.")
            ], IsDestructive: true),
        new("DeletePath", "Files", "Deletes a file (checkpointed) or non-protected directory.",
            [
                new("path", "string", "Absolute or workspace-relative target path.")
            ], IsDestructive: true),
        new("ListDirectory", "Files", "Lists files and folders inside a directory with sizes and UTC timestamps.",
            [
                new("path", "string", "Optional directory path; defaults to the active working directory.", IsRequired: false),
                new("maxEntries", "integer", "Maximum entries to return (default 200).", IsRequired: false),
                new("recursive", "boolean", "Whether to descend into subdirectories.", IsRequired: false)
            ]),
        new("SearchFiles", "Search", "Finds files by name or wildcard using es.exe when available or .NET fallback.",
            [
                new("query", "string", "Filename substring or wildcard pattern."),
                new("directory", "string", "Optional root directory to search.", IsRequired: false),
                new("maxResults", "integer", "Maximum matches to return (default 50).", IsRequired: false)
            ]),
        new("SearchText", "Search", "Searches text or regex patterns across source files while skipping bin, obj, .git, and binaries.",
            [
                new("pattern", "string", "Literal text or regex pattern."),
                new("directory", "string", "Optional root directory to scan.", IsRequired: false),
                new("fileFilter", "string", "Optional filename glob filter such as *.cs.", IsRequired: false),
                new("isRegex", "boolean", "Interpret pattern as a regular expression.", IsRequired: false),
                new("caseSensitive", "boolean", "Use case-sensitive matching.", IsRequired: false),
                new("maxResults", "integer", "Maximum matches to return (default 50).", IsRequired: false)
            ]),
        new("GetCodeOutline", "Code", "Extracts C# namespaces, types, properties, fields, methods, and line numbers using Roslyn.",
            [
                new("path", "string", "Absolute or workspace-relative C# source file path.")
            ]),
        new("WebSearch", "Web", "Runs a DuckDuckGo web search and returns titles, URLs, and snippets.",
            [
                new("query", "string", "Search query text."),
                new("maxResults", "integer", "Maximum results to return (default 10).", IsRequired: false)
            ]),
        new("FetchWeb", "Web", "Downloads an HTTP or HTTPS page and returns cleaned readable text or raw HTML.",
            [
                new("url", "string", "Absolute http:// or https:// URL."),
                new("rawHtml", "boolean", "Return raw HTML instead of extracted text.", IsRequired: false)
            ]),
        new("CaptureScreen", "Desktop", "Captures the primary screen as an inline PNG image for visual inspection.", []),
        new("Clipboard", "Desktop", "Reads text, writes text, or reads an image from the system clipboard.",
            [
                new("action", "string", "Clipboard operation.", EnumValues: ["read_text", "write_text", "read_image"]),
                new("text", "string", "Text to write when action is write_text.", IsRequired: false)
            ]),
        new("ReadToolOutput", "System", "Reads a paged slice from a previously truncated tool output reference.",
            [
                new("outputRef", "string", "Full output reference path or ephemeral URI returned by a truncated tool call."),
                new("offset", "integer", "Zero-based character offset.", IsRequired: false),
                new("length", "integer", "Maximum characters to return (default 8000).", IsRequired: false)
            ])
    ];

    static HashSet<string> ParseToolSet(string? raw)
    {
        HashSet<string> set = new(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return set;
        }

        foreach (string item in raw.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            set.Add(item);
        }

        return set;
    }

    static string GetString(JsonElement args, string name) =>
        args.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;

    static string? GetOptionalString(JsonElement args, string name) =>
        args.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    static int GetInt(JsonElement args, string name) =>
        args.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int value)
            ? value
            : 0;

    static bool GetBool(JsonElement args, string name) =>
        args.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.True;
}
