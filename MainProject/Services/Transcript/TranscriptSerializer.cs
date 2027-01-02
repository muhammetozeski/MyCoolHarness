using System.Text.Json;
using System.Text.Json.Serialization;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Transcript;

/// <summary>
/// Serializes <see cref="HarnessSession"/> transcripts to UTF-8 JSON, validates session identifiers,
/// deep-clones messages, runs pure transcript search/mutation helpers, and projects sidebar summary records.
/// </summary>
public static class TranscriptSerializer
{
    const int SearchSnippetMaxChars = 120;

    static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Serializes a session object to compact UTF-8 JSON bytes.</summary>
    /// <param name="session">Session instance to serialize.</param>
    /// <returns>UTF-8 JSON byte array.</returns>
    public static byte[] SerializeSession(HarnessSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return JsonSerializer.SerializeToUtf8Bytes(session, SerializerOptions);
    }

    /// <summary>Deserializes UTF-8 JSON bytes back into a <see cref="HarnessSession"/> instance.</summary>
    /// <param name="utf8Json">UTF-8 JSON payload bytes.</param>
    /// <returns>Deserialized session, or null when the payload is empty or invalid JSON.</returns>
    public static HarnessSession? DeserializeSession(byte[] utf8Json)
    {
        if (utf8Json.Length == 0) return null;
        try
        {
            return JsonSerializer.Deserialize<HarnessSession>(utf8Json, SerializerOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Builds a lightweight summary record from a loaded session.</summary>
    /// <param name="session">Loaded session instance.</param>
    /// <returns>Summary record suitable for sidebar listing.</returns>
    public static SessionSummary BuildSummary(HarnessSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        int visibleCount = session.Messages.Count(static m => m.Role is ChatRole.User or ChatRole.Assistant or ChatRole.System);
        int totalTokens = session.Messages.Sum(static m => m.InputTokens + m.OutputTokens);
        IReadOnlyList<string> tags = session.Tags.Count > 0 ? [.. session.Tags] : [];

        return new SessionSummary(
            session.Id,
            session.Title,
            session.WorkingDirectory,
            session.ProviderKind,
            session.ModelId,
            session.IsEphemeral,
            session.Messages.Count,
            session.UpdatedAtUtc,
            IsLockedByPassword: false,
            VisibleMessageCount: visibleCount,
            IsPinned: session.IsPinned,
            IsFavorite: session.IsFavorite,
            IsArchived: session.IsArchived,
            IsReadOnly: session.IsReadOnly,
            ParentSessionId: session.ParentSessionId,
            Tags: tags,
            TotalTokens: totalTokens,
            CreatedAtUtc: session.CreatedAtUtc);
    }

    /// <summary>Creates a deep copy of <paramref name="source"/>, including all attachments and tool call records.</summary>
    /// <param name="source">Source transcript message to clone.</param>
    /// <param name="preserveId">When true, retains <see cref="ChatMessage.Id"/> if non-empty; otherwise assigns a fresh GUID.</param>
    /// <returns>Independent cloned <see cref="ChatMessage"/> instance.</returns>
    public static ChatMessage CloneMessage(ChatMessage source, bool preserveId = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        return new ChatMessage
        {
            Id = preserveId && !string.IsNullOrWhiteSpace(source.Id) ? source.Id : Guid.NewGuid().ToString("N"),
            Role = source.Role,
            Content = source.Content ?? string.Empty,
            ThinkingContent = source.ThinkingContent ?? string.Empty,
            Attachments = [.. source.Attachments.Select(CloneAttachment)],
            ToolCalls = [.. source.ToolCalls.Select(CloneToolCall)],
            InputTokens = source.InputTokens,
            OutputTokens = source.OutputTokens,
            CacheHitTokens = source.CacheHitTokens,
            TimestampUtc = source.TimestampUtc,
            IsStreaming = false,
            ErrorMessage = source.ErrorMessage,
            ModelId = source.ModelId,
            ElapsedMs = source.ElapsedMs,
            IsBookmarked = source.IsBookmarked,
            IsCollapsed = source.IsCollapsed,
            EditedAtUtc = source.EditedAtUtc
        };
    }

    /// <summary>Creates a placeholder summary for a persisted session whose password vault is currently locked.</summary>
    /// <param name="sessionId">Filename-derived session identifier.</param>
    /// <param name="lastWriteUtc">Last file modification timestamp in UTC.</param>
    /// <returns>Locked summary record.</returns>
    public static SessionSummary BuildLockedSummary(string sessionId, DateTimeOffset lastWriteUtc) =>
        new(sessionId, "Locked Session", string.Empty, LlmProviderKind.AiStudioWeb, string.Empty,
            IsEphemeral: false, MessageCount: 0, lastWriteUtc, IsLockedByPassword: true);

    /// <summary>Validates that <paramref name="sessionId"/> is a safe single path segment without traversal characters.</summary>
    /// <param name="sessionId">Candidate session identifier.</param>
    /// <returns>Trimmed validated session identifier.</returns>
    public static string ValidateSessionId(string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        string trimmed = sessionId.Trim();
        if (!IsSafeSessionId(trimmed)) throw new ArgumentException($"Invalid session identifier '{sessionId}'.", nameof(sessionId));
        return trimmed;
    }

    /// <summary>Checks whether <paramref name="sessionId"/> contains only safe identifier characters.</summary>
    /// <param name="sessionId">Candidate identifier.</param>
    /// <returns>True if safe for filesystem naming; otherwise false.</returns>
    public static bool IsSafeSessionId(string? sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId)) return false;
        foreach (char ch in sessionId)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_')) return false;
        }

        return true;
    }

    /// <summary>Normalizes a tag sequence by trimming whitespace, dropping blanks, and deduplicating case-insensitively.</summary>
    /// <param name="tags">Raw tag strings.</param>
    /// <returns>Normalized distinct tag list.</returns>
    internal static List<string> NormalizeTags(IEnumerable<string> tags)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<string> normalized = [];
        foreach (string raw in tags)
        {
            string trimmed = (raw ?? string.Empty).Trim();
            if (trimmed.Length > 0 && seen.Add(trimmed)) normalized.Add(trimmed);
        }

        return normalized;
    }

    /// <summary>Determines how many leading messages to copy when forking up to an optional message identifier.</summary>
    /// <param name="messages">Source transcript messages.</param>
    /// <param name="upToMessageId">Optional inclusive fork boundary message identifier.</param>
    /// <returns>Number of messages to copy.</returns>
    internal static int ResolveForkTakeCount(List<ChatMessage> messages, string? upToMessageId)
    {
        if (string.IsNullOrWhiteSpace(upToMessageId)) return messages.Count;
        for (int i = 0; i < messages.Count; i++)
        {
            if (string.Equals(messages[i].Id, upToMessageId, StringComparison.Ordinal)) return i + 1;
        }

        return messages.Count;
    }

    /// <summary>Locates the zero-based index of <paramref name="messageId"/> inside <paramref name="session"/>.</summary>
    /// <param name="session">Target session.</param>
    /// <param name="messageId">Message identifier to locate.</param>
    /// <returns>Zero-based index, or -1 if not found.</returns>
    internal static int FindMessageIndex(HarnessSession session, string? messageId)
    {
        if (string.IsNullOrWhiteSpace(messageId)) return -1;
        for (int i = 0; i < session.Messages.Count; i++)
        {
            if (string.Equals(session.Messages[i].Id, messageId, StringComparison.Ordinal)) return i;
        }

        return -1;
    }

    /// <summary>Removes the message at <paramref name="index"/> while keeping assistant tool-call/tool-result pairs consistent.</summary>
    /// <param name="messages">Mutable session message list.</param>
    /// <param name="index">Index of the message to remove.</param>
    internal static void RemoveMessageWithToolPairConsistency(List<ChatMessage> messages, int index)
    {
        ChatMessage target = messages[index];
        if (target.Role == ChatRole.Assistant && target.ToolCalls.Count > 0)
        {
            HashSet<string> callIds = [.. target.ToolCalls.Select(static c => c.CallId).Where(static id => !string.IsNullOrEmpty(id))];
            messages.RemoveAt(index);
            while (index < messages.Count && messages[index].Role == ChatRole.Tool &&
                   (callIds.Count == 0 || messages[index].ToolCalls.Any(c => callIds.Contains(c.CallId))))
            {
                messages.RemoveAt(index);
            }

            return;
        }

        if (target.Role == ChatRole.Tool && target.ToolCalls.Count > 0)
        {
            HashSet<string> callIds = [.. target.ToolCalls.Select(static c => c.CallId).Where(static id => !string.IsNullOrEmpty(id))];
            for (int prev = index - 1; prev >= 0; prev--)
            {
                if (messages[prev].Role == ChatRole.Assistant && messages[prev].ToolCalls.Count > 0)
                {
                    messages[prev].ToolCalls.RemoveAll(c => callIds.Contains(c.CallId));
                    break;
                }

                if (messages[prev].Role == ChatRole.User) break;
            }
        }

        messages.RemoveAt(index);
    }

    /// <summary>Counts case-insensitive occurrences of <paramref name="needle"/> across session metadata and transcript messages.</summary>
    /// <param name="session">Session to scan.</param>
    /// <param name="needle">Trimmed non-empty search query.</param>
    /// <returns>Total match count and contextual snippet around the first match.</returns>
    internal static (int Count, string Snippet) ScanSessionForQuery(HarnessSession session, string needle)
    {
        int total = 0;
        string snippet = string.Empty;

        AccumulateMatches(session.Title, needle, ref total, ref snippet);
        AccumulateMatches(session.ModelId, needle, ref total, ref snippet);
        foreach (string tag in session.Tags) AccumulateMatches(tag, needle, ref total, ref snippet);
        AccumulateMatches(session.SessionNotes, needle, ref total, ref snippet);

        foreach (ChatMessage message in session.Messages)
        {
            AccumulateMatches(message.Content, needle, ref total, ref snippet);
            AccumulateMatches(message.ThinkingContent, needle, ref total, ref snippet);
        }

        return (total, snippet);
    }

    /// <summary>Combines global custom prompt instructions with optional per-session instructions and scratchpad notes.</summary>
    /// <param name="globalCustomPrompt">Global custom system prompt from settings.</param>
    /// <param name="session">Target session.</param>
    /// <returns>Merged custom prompt section text.</returns>
    internal static string BuildEffectiveCustomPrompt(string? globalCustomPrompt, HarnessSession session)
    {
        System.Text.StringBuilder sb = new();
        if (!string.IsNullOrWhiteSpace(globalCustomPrompt)) sb.Append(globalCustomPrompt.Trim());
        if (!string.IsNullOrWhiteSpace(session.CustomSystemPromptOverride))
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("#### Session Instructions\n\n").Append(session.CustomSystemPromptOverride.Trim());
        }

        if (!string.IsNullOrWhiteSpace(session.SessionNotes))
        {
            if (sb.Length > 0) sb.Append("\n\n");
            sb.Append("#### Session Notes\n\n").Append(session.SessionNotes.Trim());
        }

        return sb.ToString();
    }

    /// <summary>Assigns an automatic session title from the first prompt when the session still uses a default placeholder title.</summary>
    /// <param name="session">Target session.</param>
    /// <param name="promptText">First user prompt text.</param>
    /// <param name="defaultTitle">Fallback default title constant.</param>
    /// <param name="localizedUntitled">Localized untitled placeholder.</param>
    /// <param name="maxLength">Maximum characters kept before appending ellipsis.</param>
    internal static void MaybeAssignSessionTitle(HarnessSession session, string promptText, string defaultTitle, string localizedUntitled, int maxLength)
    {
        bool isDefault = string.IsNullOrWhiteSpace(session.Title) ||
            string.Equals(session.Title, defaultTitle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(session.Title, "Session", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(session.Title, localizedUntitled, StringComparison.OrdinalIgnoreCase);
        if (!isDefault || string.IsNullOrWhiteSpace(promptText)) return;
        string singleLine = promptText.Replace("\r", " ").Replace("\n", " ").Trim();
        session.Title = singleLine.Length <= maxLength ? singleLine : singleLine[..maxLength] + "...";
    }

    /// <summary>Filters and sorts session summaries for sidebar display using category, workspace, search matches, and sort order.</summary>
    /// <param name="summaries">Full summary list.</param>
    /// <param name="filter">Category filter.</param>
    /// <param name="sort">Sort order.</param>
    /// <param name="matchedIds">Optional full-text matched session identifiers.</param>
    /// <param name="searchNeedle">Optional trimmed search query for matching locked session titles.</param>
    /// <param name="workspaceFilter">Optional normalized workspace directory filter.</param>
    /// <returns>Filtered and sorted summary list.</returns>
    internal static IReadOnlyList<SessionSummary> FilterAndSortSummaries(
        IReadOnlyList<SessionSummary> summaries,
        SessionFilterKind filter,
        SessionSortOrder sort,
        HashSet<string>? matchedIds,
        string? searchNeedle,
        string? workspaceFilter)
    {
        IEnumerable<SessionSummary> query = summaries.Where(s => filter switch
        {
            SessionFilterKind.Active => !s.IsArchived,
            SessionFilterKind.PinnedOrFavorite => (s.IsPinned || s.IsFavorite) && !s.IsArchived,
            SessionFilterKind.Archived => s.IsArchived,
            SessionFilterKind.Ephemeral => s.IsEphemeral,
            SessionFilterKind.All => true,
            _ => !s.IsArchived
        });

        if (!string.IsNullOrWhiteSpace(workspaceFilter))
        {
            query = query.Where(s => !string.IsNullOrWhiteSpace(s.WorkingDirectory) &&
                string.Equals(Path.TrimEndingDirectorySeparator(s.WorkingDirectory), workspaceFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (matchedIds is not null && !string.IsNullOrWhiteSpace(searchNeedle))
        {
            query = query.Where(s => matchedIds.Contains(s.Id) ||
                (s.IsLockedByPassword && (s.Title.Contains(searchNeedle, StringComparison.OrdinalIgnoreCase) || s.Id.Contains(searchNeedle, StringComparison.OrdinalIgnoreCase))));
        }

        return sort switch
        {
            SessionSortOrder.CreatedDesc => [.. query.OrderByDescending(static s => s.IsPinned).ThenByDescending(static s => s.CreatedAtUtc ?? s.UpdatedAtUtc)],
            SessionSortOrder.TitleAsc => [.. query.OrderByDescending(static s => s.IsPinned).ThenBy(static s => s.Title, StringComparer.CurrentCultureIgnoreCase)],
            SessionSortOrder.MessageCountDesc => [.. query.OrderByDescending(static s => s.IsPinned).ThenByDescending(static s => s.VisibleMessageCount).ThenByDescending(static s => s.MessageCount)],
            SessionSortOrder.TokensDesc => [.. query.OrderByDescending(static s => s.IsPinned).ThenByDescending(static s => s.TotalTokens)],
            _ => [.. query.OrderByDescending(static s => s.IsPinned).ThenByDescending(static s => s.UpdatedAtUtc)]
        };
    }

    static void AccumulateMatches(string? text, string needle, ref int total, ref string snippet)
    {
        if (string.IsNullOrEmpty(text)) return;
        int searchFrom = 0;
        while (true)
        {
            int idx = text.IndexOf(needle, searchFrom, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) break;
            total++;
            if (snippet.Length == 0) snippet = ExtractSnippet(text, idx, needle.Length);
            searchFrom = idx + needle.Length;
        }
    }

    static string ExtractSnippet(string text, int matchIndex, int matchLength)
    {
        int contextRadius = Math.Max(20, (SearchSnippetMaxChars - matchLength) / 2);
        int start = Math.Max(0, matchIndex - contextRadius);
        int length = Math.Min(text.Length - start, SearchSnippetMaxChars);
        string slice = text.Substring(start, length).Replace("\r", " ").Replace("\n", " ").Trim();
        return $"{(start > 0 ? "..." : string.Empty)}{slice}{(start + length < text.Length ? "..." : string.Empty)}";
    }

    /// <summary>Validates that <paramref name="rawPath"/> is an existing fully qualified directory and returns its normalized path.</summary>
    /// <param name="rawPath">Candidate directory path.</param>
    /// <param name="normalizedPath">Normalized directory path when valid; otherwise empty.</param>
    /// <returns>True when the path is fully qualified and exists on disk; otherwise false.</returns>
    internal static bool TryNormalizeExistingDirectory(string? rawPath, out string normalizedPath)
    {
        normalizedPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath) || !Path.IsPathFullyQualified(rawPath.Trim())) return false;
        try
        {
            string fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath.Trim()));
            if (!Directory.Exists(fullPath)) return false;
            normalizedPath = fullPath;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    static AttachmentItem CloneAttachment(AttachmentItem item) =>
        new()
        {
            Id = item.Id, FileName = item.FileName, MimeType = item.MimeType, SizeBytes = item.SizeBytes,
            StoragePath = item.StoragePath, IsVisualImage = item.IsVisualImage, Width = item.Width,
            Height = item.Height, AddedAtUtc = item.AddedAtUtc
        };

    static ToolCallRecord CloneToolCall(ToolCallRecord call) =>
        new()
        {
            CallId = call.CallId, ToolName = call.ToolName, ArgumentsJson = call.ArgumentsJson,
            ThoughtSignature = call.ThoughtSignature, Status = call.Status, ResultSummary = call.ResultSummary,
            FullOutputRef = call.FullOutputRef, FullOutputLength = call.FullOutputLength, IsTruncated = call.IsTruncated,
            DiffBefore = call.DiffBefore, DiffAfter = call.DiffAfter, AffectedPath = call.AffectedPath,
            CheckpointId = call.CheckpointId, IsReverted = call.IsReverted, ElapsedMs = call.ElapsedMs,
            CreatedAtUtc = call.CreatedAtUtc
        };
}
