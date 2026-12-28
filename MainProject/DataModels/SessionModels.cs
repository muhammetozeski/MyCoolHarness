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
public sealed record SessionSummary(
    string Id,
    string Title,
    string WorkingDirectory,
    LlmProviderKind ProviderKind,
    string ModelId,
    bool IsEphemeral,
    int MessageCount,
    DateTimeOffset UpdatedAtUtc,
    bool IsLockedByPassword);
