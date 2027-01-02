using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.Services.Agent;

namespace MyCoolHarness.MainProject.Services.Transcript;

/// <summary>
/// Exports sessions to Markdown, zero-noise CleanMarkdown, JSON, or standalone HTML, imports sessions from JSON/Markdown files,
/// and computes aggregate session token and tool statistics.
/// </summary>
public static class SessionExportService
{
    const bool IsLogEnabled = true;
    const int MaxInlineToolArgsChars = 240;
    const string HtmlStyles = "body{background:#0f1117;color:#e6edf3;font-family:Segoe UI,system-ui,sans-serif;max-width:960px;margin:2rem auto;padding:0 1rem;line-height:1.6}header{border-bottom:1px solid #2a3140;padding-bottom:1rem;margin-bottom:1.5rem}.meta{color:#9aa4b2;font-size:.9rem}.msg{background:#161b22;border:1px solid #2a3140;border-radius:10px;padding:1rem;margin-bottom:1rem}.msg.user{border-left:4px solid #3b82f6}.msg.assistant{border-left:4px solid #10b981}.msg.tool{border-left:4px solid #f59e0b}.head{display:flex;justify-content:space-between;font-size:.85rem;color:#9aa4b2;margin-bottom:.5rem}pre{white-space:pre-wrap;word-break:break-word;background:#0b0e14;padding:.75rem;border-radius:6px;overflow-x:auto}details{margin:.5rem 0;color:#9aa4b2}.badge{display:inline-block;background:#212836;padding:2px 8px;border-radius:999px;font-size:.78rem;margin-right:6px}.err{color:#f87171}";

    static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Renders <paramref name="session"/> into the requested <see cref="SessionExportFormat"/> text.</summary>
    /// <param name="session">Source session transcript to export.</param>
    /// <param name="format">Target output representation.</param>
    /// <returns>Formatted export content string.</returns>
    public static string ExportToText(HarnessSession session, SessionExportFormat format)
    {
        ArgumentNullException.ThrowIfNull(session);
        return format switch
        {
            SessionExportFormat.FullMarkdown => BuildFullMarkdown(session),
            SessionExportFormat.CleanMarkdown => BuildCleanMarkdown(session),
            SessionExportFormat.Json => JsonSerializer.Serialize(session, IndentedJsonOptions),
            SessionExportFormat.Html => BuildStandaloneHtml(session),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported export format.")
        };
    }

    /// <summary>Exports <paramref name="session"/> atomically to <paramref name="destinationPath"/> inside <see cref="ExceptionBoundary"/>.</summary>
    /// <param name="session">Session transcript to export.</param>
    /// <param name="destinationPath">Fully qualified output file path.</param>
    /// <param name="format">Target export format.</param>
    /// <param name="ct">Cancellation token guarding asynchronous file I/O.</param>
    /// <returns>Contained operation result holding the resolved destination file path.</returns>
    public static Task<OperationResult<string>> ExportToFileAsync(
        HarnessSession session, string destinationPath, SessionExportFormat format, CancellationToken ct = default) =>
        ExceptionBoundary.RunSafelyAsync(
            async token =>
            {
                ArgumentNullException.ThrowIfNull(session);
                ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
                using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;

                string fullPath = Path.GetFullPath(destinationPath.Trim());
                if (Path.GetDirectoryName(fullPath) is { Length: > 0 } parent) Directory.CreateDirectory(parent);
                string content = ExportToText(session, format);
                await Task.Run(() => SessionCryptoService.WriteTextAtomic(fullPath, content), token).ConfigureAwait(false);
                Log($"[INFO] Exported session '{session.Id}' as {format} to '{fullPath}'.", isRun: IsLogEnabled);
                return fullPath;
            },
            ct,
            nameof(ExportToFileAsync));

    /// <summary>Imports a <c>.json</c> session export or <c>.md</c> transcript file into <see cref="TranscriptStore"/>.</summary>
    /// <param name="sourcePath">Path to the source JSON or Markdown file.</param>
    /// <param name="ct">Cancellation token guarding file reads.</param>
    /// <returns>Contained operation result holding the newly saved <see cref="HarnessSession"/>.</returns>
    public static Task<OperationResult<HarnessSession>> ImportFromFileAsync(string sourcePath, CancellationToken ct = default) =>
        ExceptionBoundary.RunSafelyAsync(
            async token =>
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
                string fullPath = Path.GetFullPath(sourcePath.Trim());
                if (!File.Exists(fullPath)) throw new FileNotFoundException("Import source file was not found.", fullPath);

                string rawText = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, token).ConfigureAwait(false);
                bool isJson = Path.GetExtension(fullPath).Equals(".json", StringComparison.OrdinalIgnoreCase) || rawText.TrimStart().StartsWith('{');
                HarnessSession imported = isJson ? ParseImportedJson(rawText, fullPath) : ParseImportedMarkdown(rawText, fullPath);

                TranscriptStore.Shared.SaveSession(imported);
                Log($"[INFO] Imported session '{imported.Id}' from '{fullPath}' ({imported.Messages.Count} message(s)).", isRun: IsLogEnabled);
                return imported;
            },
            ct,
            nameof(ImportFromFileAsync));

    /// <summary>Computes turn counts, tool outcomes, token totals, context utilization, and cumulative latency for <paramref name="session"/>.</summary>
    /// <param name="session">Target session, or null to produce a zeroed snapshot.</param>
    /// <param name="maxContextTokens">Configured context window ceiling.</param>
    /// <param name="compiledSystemPrompt">Optional compiled system prompt included in the context token estimate.</param>
    /// <returns>Computed <see cref="SessionStatisticsSnapshot"/>.</returns>
    public static SessionStatisticsSnapshot BuildStatistics(HarnessSession? session, int maxContextTokens, string compiledSystemPrompt = "")
    {
        if (session is null) return new SessionStatisticsSnapshot(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0.0, 0);

        int userTurns = 0, assistantTurns = 0, toolCalls = 0, toolOk = 0, toolFail = 0, bookmarked = 0;
        int inputTokens = 0, outputTokens = 0, cacheTokens = 0;
        long totalElapsedMs = 0;
        HashSet<string> countedCalls = new(StringComparer.Ordinal);

        foreach (ChatMessage msg in session.Messages)
        {
            if (msg.Role == ChatRole.User) userTurns++;
            else if (msg.Role == ChatRole.Assistant) assistantTurns++;
            if (msg.IsBookmarked) bookmarked++;
            inputTokens += msg.InputTokens;
            outputTokens += msg.OutputTokens;
            cacheTokens += msg.CacheHitTokens;
            totalElapsedMs += msg.ElapsedMs;

            if (msg.Role == ChatRole.Tool) continue;
            foreach (ToolCallRecord call in msg.ToolCalls)
            {
                if (!string.IsNullOrEmpty(call.CallId) && !countedCalls.Add(call.CallId)) continue;
                toolCalls++;
                if (call.Status == ToolExecutionStatus.Succeeded) toolOk++;
                else if (call.Status == ToolExecutionStatus.Failed) toolFail++;
            }
        }

        int estimated = ContextCompactor.EstimateSessionTokens(session, compiledSystemPrompt ?? string.Empty);
        double pct = maxContextTokens > 0 ? Math.Round(Math.Clamp(estimated * 100.0 / maxContextTokens, 0.0, 100.0), 1) : 0.0;
        return new SessionStatisticsSnapshot(userTurns, assistantTurns, toolCalls, toolOk, toolFail, bookmarked, inputTokens, outputTokens, cacheTokens, estimated, pct, totalElapsedMs);
    }

    static string BuildFullMarkdown(HarnessSession session)
    {
        StringBuilder sb = new();
        sb.Append("# ").AppendLine(ResolveTitle(session)).AppendLine();
        sb.AppendLine("| Field | Value |\n| --- | --- |");
        sb.Append("| Created | ").Append(session.CreatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).AppendLine(" |");
        sb.Append("| Updated | ").Append(session.UpdatedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).AppendLine(" |");
        sb.Append("| Provider | ").Append(session.ProviderKind).AppendLine(" |");
        sb.Append("| Model | ").Append(EscapeCell(session.ModelId)).AppendLine(" |");
        sb.Append("| Workspace | ").Append(EscapeCell(session.WorkingDirectory)).AppendLine(" |");
        if (session.Tags.Count > 0) sb.Append("| Tags | ").Append(EscapeCell(string.Join(", ", session.Tags))).AppendLine(" |");
        if (!string.IsNullOrWhiteSpace(session.ParentSessionId)) sb.Append("| ParentSessionId | ").Append(session.ParentSessionId).AppendLine(" |");
        sb.AppendLine();

        if (!string.IsNullOrWhiteSpace(session.SessionNotes)) sb.AppendLine("## Session Notes\n").AppendLine(session.SessionNotes.Trim()).AppendLine();

        foreach (ChatMessage msg in session.Messages)
        {
            string stamp = msg.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            string model = !string.IsNullOrWhiteSpace(msg.ModelId) ? $" · `{msg.ModelId}`" : string.Empty;
            sb.Append("## ").Append(msg.Role).Append(" (").Append(stamp).Append(')').Append(model).AppendLine(msg.IsBookmarked ? " ★" : string.Empty).AppendLine();

            if (!string.IsNullOrWhiteSpace(msg.ThinkingContent))
                sb.AppendLine("<details><summary>Thinking</summary>\n").AppendLine(msg.ThinkingContent.Trim()).AppendLine("\n</details>\n");
            if (!string.IsNullOrWhiteSpace(msg.Content)) sb.AppendLine(msg.Content.Trim()).AppendLine();
            AppendMarkdownExtras(sb, msg);
            if (!string.IsNullOrWhiteSpace(msg.ErrorMessage)) sb.Append("> Error: ").AppendLine(msg.ErrorMessage.Trim()).AppendLine();
            if (msg.InputTokens > 0 || msg.OutputTokens > 0 || msg.ElapsedMs > 0)
                sb.AppendLine($"_Tokens: in={msg.InputTokens}, out={msg.OutputTokens}, cache={msg.CacheHitTokens} · {msg.ElapsedMs} ms_\n");
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    static void AppendMarkdownExtras(StringBuilder sb, ChatMessage msg)
    {
        if (msg.Attachments.Count > 0)
        {
            sb.AppendLine("**Attachments:**");
            foreach (AttachmentItem a in msg.Attachments) sb.Append("- `").Append(a.FileName).Append("` (").Append(a.MimeType).Append(", ").Append(a.SizeBytes).AppendLine(" bytes)");
            sb.AppendLine();
        }

        if (msg.ToolCalls.Count == 0 || msg.Role == ChatRole.Tool) return;
        sb.AppendLine("**Tool Calls:**");
        foreach (ToolCallRecord call in msg.ToolCalls)
        {
            string args = call.ArgumentsJson.Length <= MaxInlineToolArgsChars ? call.ArgumentsJson : call.ArgumentsJson[..MaxInlineToolArgsChars] + "...";
            sb.Append("- `").Append(call.ToolName).Append("` [").Append(call.Status).Append("] (").Append(call.ElapsedMs).Append(" ms)");
            if (!string.IsNullOrWhiteSpace(call.ResultSummary)) sb.Append(" — ").Append(call.ResultSummary);
            sb.AppendLine().Append("  - Args: `").Append(args.Replace("\r", " ").Replace("\n", " ")).AppendLine("`");
        }

        sb.AppendLine();
    }

    static string BuildCleanMarkdown(HarnessSession session)
    {
        StringBuilder sb = new();
        sb.Append("# ").AppendLine(ResolveTitle(session)).AppendLine();
        foreach (ChatMessage msg in session.Messages)
        {
            if (msg.Role is not (ChatRole.User or ChatRole.Assistant) || string.IsNullOrWhiteSpace(msg.Content)) continue;
            sb.Append("## ").AppendLine(msg.Role == ChatRole.User ? "User" : "Assistant").AppendLine().AppendLine(msg.Content.Trim()).AppendLine();
        }

        return sb.ToString().TrimEnd() + Environment.NewLine;
    }

    static string BuildStandaloneHtml(HarnessSession session)
    {
        string title = WebUtility.HtmlEncode(ResolveTitle(session));
        StringBuilder sb = new();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\" /><title>").Append(title)
            .Append("</title><style>").Append(HtmlStyles).AppendLine("</style></head><body>");
        sb.Append("<header><h1>").Append(title).Append("</h1><div class=\"meta\">")
            .Append(WebUtility.HtmlEncode($"{session.ProviderKind} · {session.ModelId} · {session.WorkingDirectory}"))
            .AppendLine("</div></header>");

        foreach (ChatMessage msg in session.Messages)
        {
            sb.Append("<section class=\"msg ").Append(msg.Role.ToString().ToLowerInvariant()).Append("\"><div class=\"head\"><strong>").Append(msg.Role);
            if (!string.IsNullOrWhiteSpace(msg.ModelId)) sb.Append(" · ").Append(WebUtility.HtmlEncode(msg.ModelId));
            sb.Append("</strong><span>").Append(msg.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")).AppendLine("</span></div>");

            if (!string.IsNullOrWhiteSpace(msg.ThinkingContent))
                sb.Append("<details><summary>Thinking</summary><pre>").Append(WebUtility.HtmlEncode(msg.ThinkingContent)).AppendLine("</pre></details>");
            if (!string.IsNullOrWhiteSpace(msg.Content))
                sb.Append("<pre>").Append(WebUtility.HtmlEncode(msg.Content)).AppendLine("</pre>");
            if (!string.IsNullOrWhiteSpace(msg.ErrorMessage))
                sb.Append("<p class=\"err\">").Append(WebUtility.HtmlEncode(msg.ErrorMessage)).AppendLine("</p>");
            if (msg.InputTokens > 0 || msg.OutputTokens > 0 || msg.ElapsedMs > 0)
                sb.Append("<div><span class=\"badge\">in ").Append(msg.InputTokens).Append("</span><span class=\"badge\">out ")
                    .Append(msg.OutputTokens).Append("</span><span class=\"badge\">").Append(msg.ElapsedMs).AppendLine(" ms</span></div>");
            sb.AppendLine("</section>");
        }

        return sb.AppendLine("</body></html>").ToString();
    }

    static HarnessSession ParseImportedJson(string rawJson, string sourcePath)
    {
        HarnessSession parsed = JsonSerializer.Deserialize<HarnessSession>(rawJson, IndentedJsonOptions)
            ?? throw new InvalidDataException($"Could not deserialize session JSON from '{sourcePath}'.");
        parsed.Id = Guid.NewGuid().ToString("N");
        parsed.IsEphemeral = false;
        parsed.AiStudioPromptUrl = null;
        parsed.UpdatedAtUtc = DateTimeOffset.UtcNow;
        parsed.Title = string.IsNullOrWhiteSpace(parsed.Title) ? Path.GetFileNameWithoutExtension(sourcePath) : parsed.Title.Trim();
        parsed.WorkingDirectory = string.IsNullOrWhiteSpace(parsed.WorkingDirectory) || !Directory.Exists(parsed.WorkingDirectory)
            ? AppPaths.ResolveDefaultWorkingDirectory() : parsed.WorkingDirectory;
        parsed.ModelId = string.IsNullOrWhiteSpace(parsed.ModelId) ? AppConstants.DefaultModelId : parsed.ModelId;
        parsed.Tags ??= [];
        parsed.Messages ??= [];

        foreach (ChatMessage msg in parsed.Messages)
        {
            if (string.IsNullOrWhiteSpace(msg.Id)) msg.Id = Guid.NewGuid().ToString("N");
            msg.IsStreaming = false;
            msg.Attachments ??= [];
            msg.ToolCalls ??= [];
        }

        return parsed;
    }

    static HarnessSession ParseImportedMarkdown(string rawMarkdown, string sourcePath)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string title = Path.GetFileNameWithoutExtension(sourcePath);
        List<ChatMessage> messages = [];
        ChatRole? currentRole = null;
        StringBuilder body = new();

        foreach (string line in rawMarkdown.Replace("\r\n", "\n").Split('\n'))
        {
            if (line.StartsWith("# ", StringComparison.Ordinal) && messages.Count == 0 && currentRole is null)
            {
                if (line[2..].Trim() is { Length: > 0 } h) title = h;
                continue;
            }

            if (TryParseRoleHeading(line, out ChatRole role))
            {
                FlushMarkdownMessage(messages, currentRole, body, now);
                currentRole = role;
                body.Clear();
                continue;
            }

            body.AppendLine(line);
        }

        FlushMarkdownMessage(messages, currentRole, body, now);
        if (messages.Count == 0 && !string.IsNullOrWhiteSpace(rawMarkdown))
            messages.Add(new ChatMessage { Id = Guid.NewGuid().ToString("N"), Role = ChatRole.User, Content = rawMarkdown.Trim(), TimestampUtc = now });

        return new HarnessSession
        {
            Id = Guid.NewGuid().ToString("N"), Title = string.IsNullOrWhiteSpace(title) ? Strings.SessionUntitled : title,
            WorkingDirectory = AppPaths.ResolveDefaultWorkingDirectory(), ProviderKind = LlmProviderKind.AiStudioWeb,
            ModelId = AppConstants.DefaultModelId, IsEphemeral = false, CreatedAtUtc = now, UpdatedAtUtc = now, Messages = messages
        };
    }

    static bool TryParseRoleHeading(string line, out ChatRole role)
    {
        role = ChatRole.User;
        if (!line.StartsWith("## ", StringComparison.Ordinal)) return false;
        string token = line[3..].Trim();
        if (token.StartsWith("User", StringComparison.OrdinalIgnoreCase)) { role = ChatRole.User; return true; }
        if (token.StartsWith("Assistant", StringComparison.OrdinalIgnoreCase)) { role = ChatRole.Assistant; return true; }
        if (token.StartsWith("System", StringComparison.OrdinalIgnoreCase)) { role = ChatRole.System; return true; }
        return false;
    }

    static void FlushMarkdownMessage(List<ChatMessage> target, ChatRole? role, StringBuilder body, DateTimeOffset timestamp)
    {
        if (role is null || body.ToString().Trim() is not { Length: > 0 } text) return;
        target.Add(new ChatMessage { Id = Guid.NewGuid().ToString("N"), Role = role.Value, Content = text, TimestampUtc = timestamp });
    }

    static string ResolveTitle(HarnessSession session) => string.IsNullOrWhiteSpace(session.Title) ? Strings.SessionUntitled : session.Title;

    static string EscapeCell(string? value) => (value ?? string.Empty).Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
