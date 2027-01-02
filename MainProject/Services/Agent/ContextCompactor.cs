using System.Text;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Estimates session token utilization and compacts older transcript turns into a single summary message
/// while preserving recent turns and keeping assistant tool-call/tool-result pairs intact.
/// </summary>
public static class ContextCompactor
{
    const bool IsLogEnabled = true;
    const int CharsPerToken = 4;
    const int VisualImageTokenEstimate = 258;
    const int NonImageAttachmentTokenEstimate = 40;
    const int DefaultKeepRecentMessages = 8;
    const int ManualKeepRecentMessages = 4;
    const int MaxSnippetCharsPerMessage = 280;
    const int MaxSummaryTotalChars = 6_000;

    /// <summary>Estimates total context tokens consumed by <paramref name="systemPrompt"/> and all transcript messages.</summary>
    /// <param name="session">Target session transcript.</param>
    /// <param name="systemPrompt">Compiled system prompt text for the upcoming turn.</param>
    /// <returns>Approximate token count.</returns>
    public static int EstimateSessionTokens(HarnessSession session, string systemPrompt)
    {
        ArgumentNullException.ThrowIfNull(session);
        int totalChars = systemPrompt?.Length ?? 0;
        int attachmentTokens = 0;

        foreach (ChatMessage message in session.Messages)
        {
            totalChars += message.Content?.Length ?? 0;
            totalChars += message.ThinkingContent?.Length ?? 0;
            foreach (ToolCallRecord call in message.ToolCalls)
            {
                totalChars += call.ToolName.Length + call.ArgumentsJson.Length + call.ResultSummary.Length;
            }

            foreach (AttachmentItem attachment in message.Attachments)
            {
                attachmentTokens += attachment.IsVisualImage ? VisualImageTokenEstimate : NonImageAttachmentTokenEstimate;
            }
        }

        return ((totalChars + (CharsPerToken - 1)) / CharsPerToken) + attachmentTokens;
    }

    /// <summary>Determines whether the session exceeds <paramref name="maxContextTokens"/> * <paramref name="triggerRatio"/>.</summary>
    /// <param name="session">Target session transcript.</param>
    /// <param name="systemPrompt">Compiled system prompt text.</param>
    /// <param name="maxContextTokens">Configured context window ceiling.</param>
    /// <param name="triggerRatio">Fraction of <paramref name="maxContextTokens"/> at which compaction triggers.</param>
    /// <returns>True when estimated token usage meets or exceeds the compaction threshold.</returns>
    public static bool ShouldCompact(HarnessSession session, string systemPrompt, int maxContextTokens, double triggerRatio)
    {
        if (maxContextTokens <= 0 || session.Messages.Count <= DefaultKeepRecentMessages)
        {
            return false;
        }

        double clampedRatio = Math.Clamp(triggerRatio, 0.25, 0.98);
        int threshold = (int)(maxContextTokens * clampedRatio);
        return EstimateSessionTokens(session, systemPrompt) >= threshold;
    }

    /// <summary>Compacts older messages in place when token usage crosses the threshold, returning true if the transcript changed.</summary>
    /// <param name="session">Session whose <see cref="HarnessSession.Messages"/> list may be compacted.</param>
    /// <param name="systemPrompt">Compiled system prompt text.</param>
    /// <param name="maxContextTokens">Configured context window ceiling.</param>
    /// <param name="triggerRatio">Fraction of <paramref name="maxContextTokens"/> triggering compaction.</param>
    /// <param name="keepRecentMessages">Minimum number of trailing messages preserved verbatim.</param>
    /// <returns>True when older messages were folded into a summary message; otherwise false.</returns>
    public static bool CompactIfNeeded(
        HarnessSession session,
        string systemPrompt,
        int maxContextTokens,
        double triggerRatio,
        int keepRecentMessages = DefaultKeepRecentMessages)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (maxContextTokens <= 0 || keepRecentMessages < 1)
        {
            return false;
        }

        double clampedRatio = Math.Clamp(triggerRatio, 0.25, 0.98);
        int threshold = (int)(maxContextTokens * clampedRatio);
        int beforeTokens = EstimateSessionTokens(session, systemPrompt);
        if (beforeTokens < threshold || session.Messages.Count <= keepRecentMessages + 1)
        {
            return false;
        }

        int splitIndex = FindSafeSplitIndex(session.Messages, session.Messages.Count - keepRecentMessages);
        if (splitIndex <= 1)
        {
            return false;
        }

        _ = ApplyCompactionAt(session, splitIndex, systemPrompt, beforeTokens);
        return true;
    }

    /// <summary>Forces immediate compaction of older transcript turns regardless of token threshold.</summary>
    /// <param name="session">Session whose <see cref="HarnessSession.Messages"/> list will be compacted.</param>
    /// <param name="keepRecentMessages">Minimum number of trailing messages preserved verbatim.</param>
    /// <param name="systemPrompt">Optional compiled system prompt included in token estimates.</param>
    /// <returns>Compaction status, token counts before and after compaction, and count of folded messages.</returns>
    public static (bool Compacted, int BeforeTokens, int AfterTokens, int FoldedCount) CompactNow(
        HarnessSession session,
        int keepRecentMessages = ManualKeepRecentMessages,
        string systemPrompt = "")
    {
        ArgumentNullException.ThrowIfNull(session);
        string safePrompt = systemPrompt ?? string.Empty;
        int beforeTokens = EstimateSessionTokens(session, safePrompt);
        if (keepRecentMessages < 1 || session.Messages.Count <= keepRecentMessages + 1)
        {
            return (false, beforeTokens, beforeTokens, 0);
        }

        int splitIndex = FindSafeSplitIndex(session.Messages, session.Messages.Count - keepRecentMessages);
        if (splitIndex <= 0)
        {
            return (false, beforeTokens, beforeTokens, 0);
        }

        int afterTokens = ApplyCompactionAt(session, splitIndex, safePrompt, beforeTokens);
        return (true, beforeTokens, afterTokens, splitIndex);
    }

    static int ApplyCompactionAt(HarnessSession session, int splitIndex, string systemPrompt, int beforeTokens)
    {
        string summaryText = BuildSummaryText(session.Messages, splitIndex);
        ChatMessage summaryMessage = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Role = ChatRole.System,
            Content = summaryText,
            TimestampUtc = DateTimeOffset.UtcNow
        };

        List<ChatMessage> tail = session.Messages.GetRange(splitIndex, session.Messages.Count - splitIndex);
        session.Messages.Clear();
        session.Messages.Add(summaryMessage);
        session.Messages.AddRange(tail);

        int afterTokens = EstimateSessionTokens(session, systemPrompt);
        Log($"[ContextCompactor] Compacted {splitIndex} message(s) for session '{session.Id}': ~{beforeTokens} -> ~{afterTokens} tokens.", isRun: IsLogEnabled);
        return afterTokens;
    }

    static int FindSafeSplitIndex(List<ChatMessage> messages, int proposedIndex)
    {
        int index = Math.Clamp(proposedIndex, 0, messages.Count);
        while (index > 0 && messages[index].Role == ChatRole.Tool)
        {
            index--;
        }

        if (index > 0 && messages[index - 1].Role == ChatRole.Assistant && messages[index - 1].ToolCalls.Count > 0 &&
            index < messages.Count && messages[index].Role == ChatRole.Tool)
        {
            index--;
        }

        return index;
    }

    static string BuildSummaryText(List<ChatMessage> messages, int count)
    {
        StringBuilder builder = new();
        builder.AppendLine($"Compacted summary of {count} earlier message(s):");

        for (int i = 0; i < count; i++)
        {
            if (builder.Length >= MaxSummaryTotalChars)
            {
                builder.AppendLine("... [additional earlier turns omitted]");
                break;
            }

            ChatMessage msg = messages[i];
            string snippet = CollapseAndTrim(msg.Content, MaxSnippetCharsPerMessage);
            if (msg.ToolCalls.Count > 0)
            {
                string toolNames = string.Join(", ", msg.ToolCalls.Select(static call => $"{call.ToolName}({call.Status})"));
                builder.Append("- ").Append(msg.Role).Append(" [tools: ").Append(toolNames).Append("]: ").AppendLine(snippet);
            }
            else
            {
                builder.Append("- ").Append(msg.Role).Append(": ").AppendLine(snippet);
            }
        }

        return builder.ToString().TrimEnd();
    }

    static string CollapseAndTrim(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return "(empty)";
        }

        string singleLine = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return singleLine.Length <= maxChars ? singleLine : singleLine[..maxChars] + "...";
    }
}
