using System.Threading;

namespace MyCoolHarness.MainProject.DataModels;

/// <summary>Defines one parameter inside a tool JSON Schema declaration.</summary>
/// <param name="Name">Parameter property name.</param>
/// <param name="JsonType">Canonical lowercase JSON Schema type (<c>string</c>, <c>integer</c>, <c>number</c>, <c>boolean</c>, <c>array</c>, or <c>object</c>).</param>
/// <param name="Description">Concrete usage description surfaced to the model.</param>
/// <param name="IsRequired">Whether callers must supply this parameter.</param>
/// <param name="ArrayItemType">Element JSON Schema type when <paramref name="JsonType"/> is <c>array</c>.</param>
/// <param name="EnumValues">Optional allowed literal values for constrained string parameters.</param>
public sealed record ToolParameterSchema(
    string Name,
    string JsonType,
    string Description,
    bool IsRequired = true,
    string? ArrayItemType = null,
    IReadOnlyList<string>? EnumValues = null);

/// <summary>Describes a callable tool registered with the harness tool registry.</summary>
/// <param name="Name">Unique tool identifier used in model function calls.</param>
/// <param name="Category">Logical tool group name.</param>
/// <param name="Description">Concise description of what the tool does.</param>
/// <param name="Parameters">Ordered parameter schemas accepted by the tool.</param>
/// <param name="IsDestructive">Whether executing the tool mutates or removes user state and merits approval checks.</param>
public sealed record ToolDefinition(
    string Name,
    string Category,
    string Description,
    IReadOnlyList<ToolParameterSchema> Parameters,
    bool IsDestructive = false);

/// <summary>Provides ambient session details to a running tool handler.</summary>
/// <param name="SessionId">Identifier of the session invoking the tool.</param>
/// <param name="WorkingDirectory">Active workspace root directory.</param>
/// <param name="IsEphemeral">Whether persistent disk checkpoints and logs are suppressed.</param>
/// <param name="CancellationToken">Token used to abort long-running execution.</param>
public sealed record ToolExecutionContext(
    string SessionId,
    string WorkingDirectory,
    bool IsEphemeral,
    CancellationToken CancellationToken);

/// <summary>Captures the text output, diff metadata, and optional visual payload returned by a tool call.</summary>
/// <param name="Succeeded">Whether the tool finished without error.</param>
/// <param name="Output">Primary text payload sent back to the model.</param>
/// <param name="Summary">Short single-line summary for transcript cards.</param>
/// <param name="AffectedPath">Target file or directory path touched by the tool.</param>
/// <param name="DiffBefore">File content before modification, when captured.</param>
/// <param name="DiffAfter">File content after modification, when captured.</param>
/// <param name="CheckpointId">Identifier of the undo checkpoint created for this change.</param>
/// <param name="InlineImageBase64">Optional base64-encoded image returned for visual inspection.</param>
/// <param name="InlineImageMimeType">MIME media type for <paramref name="InlineImageBase64"/>.</param>
/// <param name="ErrorMessage">Error message when <paramref name="Succeeded"/> is false.</param>
public sealed record ToolExecutionResult(
    bool Succeeded,
    string Output,
    string Summary,
    string? AffectedPath = null,
    string? DiffBefore = null,
    string? DiffAfter = null,
    string? CheckpointId = null,
    string? InlineImageBase64 = null,
    string? InlineImageMimeType = null,
    string? ErrorMessage = null);

/// <summary>Describes a live or recently terminated process managed by the harness.</summary>
/// <param name="Pid">Operating system process identifier.</param>
/// <param name="Name">Executable or logical process label.</param>
/// <param name="Kind">Tracked process category.</param>
/// <param name="SessionId">Owning session identifier.</param>
/// <param name="StartedAtUtc">Process launch timestamp in UTC.</param>
/// <param name="CommandPreview">Short preview of the launched command line.</param>
/// <param name="IsRunning">Whether the process is currently alive.</param>
public sealed record TrackedProcessInfo(
    int Pid,
    string Name,
    TrackedProcessKind Kind,
    string SessionId,
    DateTimeOffset StartedAtUtc,
    string CommandPreview,
    bool IsRunning);

/// <summary>Records a saved file snapshot allowing rollback after a file-mutating tool call.</summary>
/// <param name="CheckpointId">Unique checkpoint identifier.</param>
/// <param name="SessionId">Session that created the checkpoint.</param>
/// <param name="TargetPath">Original absolute filesystem path.</param>
/// <param name="ExistedBefore">Whether the target path existed prior to the tool call.</param>
/// <param name="StorageRef">Disk backup path or in-memory storage reference.</param>
/// <param name="CreatedAtUtc">Checkpoint creation timestamp in UTC.</param>
/// <param name="IsReverted">Whether the checkpoint has already been restored.</param>
public sealed record FileCheckpointRecord(
    string CheckpointId,
    string SessionId,
    string TargetPath,
    bool ExistedBefore,
    string StorageRef,
    DateTimeOffset CreatedAtUtc,
    bool IsReverted);
