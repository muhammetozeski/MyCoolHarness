namespace MyCoolHarness.MainProject.DataModels;

/// <summary>Represents a file or image attached to a chat message.</summary>
public sealed class AttachmentItem
{
    /// <summary>Gets or sets the unique attachment identifier.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the display file name.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Gets or sets the detected MIME media type.</summary>
    public string MimeType { get; set; } = string.Empty;

    /// <summary>Gets or sets the payload size in bytes.</summary>
    public long SizeBytes { get; set; }

    /// <summary>Gets or sets the persisted disk path or ephemeral RAM reference URI.</summary>
    public string StoragePath { get; set; } = string.Empty;

    /// <summary>Gets or sets whether this attachment is a visual image payload.</summary>
    public bool IsVisualImage { get; set; }

    /// <summary>Gets or sets image width in pixels, or zero for non-images.</summary>
    public int Width { get; set; }

    /// <summary>Gets or sets image height in pixels, or zero for non-images.</summary>
    public int Height { get; set; }

    /// <summary>Gets or sets when the attachment was added in UTC.</summary>
    public DateTimeOffset AddedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Stores invocation metadata, diff snapshots, and execution outcome for one tool call.</summary>
public sealed class ToolCallRecord
{
    /// <summary>Gets or sets the provider-assigned or generated call identifier.</summary>
    public string CallId { get; set; } = string.Empty;

    /// <summary>Gets or sets the registered tool name.</summary>
    public string ToolName { get; set; } = string.Empty;

    /// <summary>Gets or sets the raw JSON argument object passed to the tool.</summary>
    public string ArgumentsJson { get; set; } = "{}";

    /// <summary>Gets or sets the opaque Gemini thinking signature echoed back on subsequent API turns.</summary>
    public string? ThoughtSignature { get; set; }

    /// <summary>Gets or sets the current execution state.</summary>
    public ToolExecutionStatus Status { get; set; } = ToolExecutionStatus.PendingApproval;

    /// <summary>Gets or sets the compact summary returned to the UI and transcript.</summary>
    public string ResultSummary { get; set; } = string.Empty;

    /// <summary>Gets or sets the reference key or path containing full untruncated output.</summary>
    public string? FullOutputRef { get; set; }

    /// <summary>Gets or sets the total character length of the full tool output.</summary>
    public int FullOutputLength { get; set; }

    /// <summary>Gets or sets whether the inline output was truncated by the output guard.</summary>
    public bool IsTruncated { get; set; }

    /// <summary>Gets or sets file content captured before modification.</summary>
    public string? DiffBefore { get; set; }

    /// <summary>Gets or sets file content captured after modification.</summary>
    public string? DiffAfter { get; set; }

    /// <summary>Gets or sets the filesystem path affected by this call, when applicable.</summary>
    public string? AffectedPath { get; set; }

    /// <summary>Gets or sets the checkpoint identifier allowing file revert.</summary>
    public string? CheckpointId { get; set; }

    /// <summary>Gets or sets whether the associated checkpoint has been reverted.</summary>
    public bool IsReverted { get; set; }

    /// <summary>Gets or sets execution duration in milliseconds.</summary>
    public long ElapsedMs { get; set; }

    /// <summary>Gets or sets when the tool call record was created in UTC.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Represents a single message inside a session transcript.</summary>
public sealed class ChatMessage
{
    /// <summary>Gets or sets the unique message identifier.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the author role.</summary>
    public ChatRole Role { get; set; }

    /// <summary>Gets or sets the rendered text content.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Gets or sets the reasoning text produced alongside the response.</summary>
    public string ThinkingContent { get; set; } = string.Empty;

    /// <summary>Gets or sets files and images attached to this message.</summary>
    public List<AttachmentItem> Attachments { get; set; } = [];

    /// <summary>Gets or sets tool invocations requested during this message turn.</summary>
    public List<ToolCallRecord> ToolCalls { get; set; } = [];

    /// <summary>Gets or sets prompt input tokens reported for this message.</summary>
    public int InputTokens { get; set; }

    /// <summary>Gets or sets generated output tokens reported for this message.</summary>
    public int OutputTokens { get; set; }

    /// <summary>Gets or sets cached prompt tokens reused during this turn.</summary>
    public int CacheHitTokens { get; set; }

    /// <summary>Gets or sets the message timestamp in UTC.</summary>
    public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Gets or sets whether streaming updates are still arriving for this message.</summary>
    public bool IsStreaming { get; set; }

    /// <summary>Gets or sets the provider error text if this turn failed.</summary>
    public string? ErrorMessage { get; set; }

    /// <summary>Gets or sets the model identifier that generated this assistant turn.</summary>
    public string? ModelId { get; set; }

    /// <summary>Gets or sets the generation duration in milliseconds.</summary>
    public long ElapsedMs { get; set; }

    /// <summary>Gets or sets whether this message is starred or bookmarked.</summary>
    public bool IsBookmarked { get; set; }

    /// <summary>Gets or sets whether this message card is collapsed in the UI.</summary>
    public bool IsCollapsed { get; set; }

    /// <summary>Gets or sets the UTC timestamp when this message was last edited.</summary>
    public DateTimeOffset? EditedAtUtc { get; set; }
}

/// <summary>Holds the full state and message transcript for one harness conversation session.</summary>
public sealed class HarnessSession
{
    /// <summary>Gets or sets the unique session identifier.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the user-visible session title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the active workspace root directory for tools and rules.</summary>
    public string WorkingDirectory { get; set; } = string.Empty;

    /// <summary>Gets or sets the backend provider assigned to this session.</summary>
    public LlmProviderKind ProviderKind { get; set; } = LlmProviderKind.AiStudioWeb;

    /// <summary>Gets or sets the selected model identifier.</summary>
    public string ModelId { get; set; } = string.Empty;

    /// <summary>Gets or sets the requested reasoning level.</summary>
    public ThinkingLevel ThinkingLevel { get; set; } = ThinkingLevel.High;

    /// <summary>Gets or sets whether persistence to disk and logs is suppressed for this session.</summary>
    public bool IsEphemeral { get; set; }

    /// <summary>Gets or sets the persisted AI Studio conversation URL for resuming the same web chat.</summary>
    public string? AiStudioPromptUrl { get; set; }

    /// <summary>Gets or sets when the session was created in UTC.</summary>
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Gets or sets when the session was last modified in UTC.</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Gets or sets the ordered transcript messages.</summary>
    public List<ChatMessage> Messages { get; set; } = [];

    /// <summary>Gets or sets whether this session is pinned to the top of the sidebar.</summary>
    public bool IsPinned { get; set; }

    /// <summary>Gets or sets whether this session is marked as a favorite.</summary>
    public bool IsFavorite { get; set; }

    /// <summary>Gets or sets whether this session is archived out of the active sidebar list.</summary>
    public bool IsArchived { get; set; }

    /// <summary>Gets or sets whether transcript mutations and new turns are blocked for this session.</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>Gets or sets the source session identifier when this session was forked.</summary>
    public string? ParentSessionId { get; set; }

    /// <summary>Gets or sets the source message identifier at which this session was forked.</summary>
    public string? ForkedFromMessageId { get; set; }

    /// <summary>Gets or sets user-assigned organizational tags for this session.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Gets or sets freeform scratchpad notes injected into the session's live context.</summary>
    public string SessionNotes { get; set; } = string.Empty;

    /// <summary>Gets or sets optional per-session system prompt instructions appended to the global custom prompt.</summary>
    public string CustomSystemPromptOverride { get; set; } = string.Empty;
}

/// <summary>Summarizes a stored session for sidebar listing without loading its full message body.</summary>
/// <param name="Id">Unique session identifier.</param>
/// <param name="Title">Display title.</param>
/// <param name="WorkingDirectory">Associated workspace root directory.</param>
/// <param name="ProviderKind">Assigned provider backend.</param>
/// <param name="ModelId">Selected model identifier.</param>
/// <param name="IsEphemeral">Whether this session stays strictly in RAM.</param>
/// <param name="MessageCount">Total stored message count.</param>
/// <param name="UpdatedAtUtc">Last modification timestamp in UTC.</param>
/// <param name="IsLockedByPassword">Whether unlocking this session requires a user password.</param>
/// <param name="VisibleMessageCount">Count of human-visible user, assistant, and system messages.</param>
/// <param name="IsPinned">Whether the session is pinned to the top of the sidebar.</param>
/// <param name="IsFavorite">Whether the session is starred as a favorite.</param>
/// <param name="IsArchived">Whether the session is archived.</param>
/// <param name="IsReadOnly">Whether the session is locked against edits and new turns.</param>
/// <param name="ParentSessionId">Optional parent session identifier when forked.</param>
/// <param name="Tags">Optional read-only snapshot of session tags.</param>
/// <param name="TotalTokens">Total reported input plus output tokens across messages.</param>
/// <param name="CreatedAtUtc">Optional creation timestamp in UTC for sorting.</param>
public sealed record SessionSummary(
    string Id,
    string Title,
    string WorkingDirectory,
    LlmProviderKind ProviderKind,
    string ModelId,
    bool IsEphemeral,
    int MessageCount,
    DateTimeOffset UpdatedAtUtc,
    bool IsLockedByPassword,
    int VisibleMessageCount = 0,
    bool IsPinned = false,
    bool IsFavorite = false,
    bool IsArchived = false,
    bool IsReadOnly = false,
    string? ParentSessionId = null,
    IReadOnlyList<string>? Tags = null,
    int TotalTokens = 0,
    DateTimeOffset? CreatedAtUtc = null);

/// <summary>Selects the output format produced when exporting a session transcript.</summary>
public enum SessionExportFormat
{
    /// <summary>Full Markdown transcript including metadata, thinking blocks, tool summaries, and token stats.</summary>
    FullMarkdown,

    /// <summary>Zero-noise User and Assistant Markdown dialogue without thinking traces or raw tool output.</summary>
    CleanMarkdown,

    /// <summary>Indented UTF-8 JSON representation of the full session object.</summary>
    Json,

    /// <summary>Standalone self-contained dark-themed HTML document.</summary>
    Html
}

/// <summary>Controls how filtered session summaries are ordered in the sidebar.</summary>
public enum SessionSortOrder
{
    /// <summary>Most recently updated sessions first.</summary>
    UpdatedDesc,

    /// <summary>Most recently created sessions first.</summary>
    CreatedDesc,

    /// <summary>Alphabetical ascending order by session title.</summary>
    TitleAsc,

    /// <summary>Sessions with the highest message count first.</summary>
    MessageCountDesc,

    /// <summary>Sessions with the highest reported token total first.</summary>
    TokensDesc
}

/// <summary>Controls which subset of sessions is displayed in the sidebar.</summary>
public enum SessionFilterKind
{
    /// <summary>Non-archived sessions.</summary>
    Active,

    /// <summary>Pinned or favorited non-archived sessions.</summary>
    PinnedOrFavorite,

    /// <summary>Archived sessions only.</summary>
    Archived,

    /// <summary>RAM-only ephemeral sessions only.</summary>
    Ephemeral,

    /// <summary>All sessions regardless of archive or ephemeral status.</summary>
    All
}

/// <summary>Represents a full-text search hit across stored session metadata and transcript messages.</summary>
/// <param name="SessionId">Matched session identifier.</param>
/// <param name="Title">Display title of the matched session.</param>
/// <param name="MatchSnippet">Short contextual excerpt around the first matched term.</param>
/// <param name="MatchCount">Total occurrences of the query found inside the session.</param>
public sealed record SessionSearchHit(
    string SessionId,
    string Title,
    string MatchSnippet,
    int MatchCount);

/// <summary>Aggregates turn counts, tool outcomes, token usage, and latency metrics for one session.</summary>
/// <param name="UserTurns">Number of user messages.</param>
/// <param name="AssistantTurns">Number of assistant messages.</param>
/// <param name="ToolCallCount">Total distinct tool calls invoked.</param>
/// <param name="ToolSucceededCount">Number of tool calls that completed with <see cref="ToolExecutionStatus.Succeeded"/>.</param>
/// <param name="ToolFailedCount">Number of tool calls that ended with <see cref="ToolExecutionStatus.Failed"/>.</param>
/// <param name="BookmarkedCount">Number of bookmarked messages.</param>
/// <param name="TotalInputTokens">Sum of reported prompt input tokens.</param>
/// <param name="TotalOutputTokens">Sum of reported generated output tokens.</param>
/// <param name="TotalCacheHitTokens">Sum of reported cached prompt tokens.</param>
/// <param name="EstimatedContextTokens">Estimated current context token footprint.</param>
/// <param name="ContextUtilizationPercent">Estimated context footprint as a percentage of the configured maximum window.</param>
/// <param name="TotalElapsedMs">Sum of assistant generation durations in milliseconds.</param>
public sealed record SessionStatisticsSnapshot(
    int UserTurns,
    int AssistantTurns,
    int ToolCallCount,
    int ToolSucceededCount,
    int ToolFailedCount,
    int BookmarkedCount,
    int TotalInputTokens,
    int TotalOutputTokens,
    int TotalCacheHitTokens,
    int EstimatedContextTokens,
    double ContextUtilizationPercent,
    long TotalElapsedMs);

/// <summary>Represents a reusable built-in or user-authored prompt template.</summary>
public sealed class PromptTemplateItem
{
    /// <summary>Gets or sets the unique template identifier.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Gets or sets the display title shown in template pickers.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Gets or sets the grouping category label.</summary>
    public string Category { get; set; } = string.Empty;

    /// <summary>Gets or sets the template prompt body supporting placeholder variables.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Gets or sets whether this template ships built into the application.</summary>
    public bool IsBuiltIn { get; set; }

    /// <summary>Gets or sets when the template was last updated in UTC.</summary>
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
}
