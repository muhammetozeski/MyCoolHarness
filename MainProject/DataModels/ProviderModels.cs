namespace MyCoolHarness.MainProject.DataModels;

/// <summary>Describes capabilities and optional local artifact paths for a selectable LLM model.</summary>
/// <param name="Id">Canonical model identifier sent to the provider.</param>
/// <param name="DisplayName">Human-readable label shown in model selectors.</param>
/// <param name="ProviderKind">Backend provider that serves this model.</param>
/// <param name="ContextWindowTokens">Maximum combined input and output token budget.</param>
/// <param name="MaxOutputTokens">Maximum output tokens per response turn.</param>
/// <param name="SupportsThinking">Whether the model supports extended reasoning output.</param>
/// <param name="SupportsNativeTools">Whether the model supports structured tool declarations and calls.</param>
/// <param name="SupportsVision">Whether the model accepts image attachments.</param>
/// <param name="LocalFilePath">Path to the local GGUF model file for <see cref="LlmProviderKind.LlamaCpp"/>.</param>
/// <param name="MmprojFilePath">Path to the optional local multimodal projector file for vision inference.</param>
public sealed record ModelDescriptor(
    string Id,
    string DisplayName,
    LlmProviderKind ProviderKind,
    int ContextWindowTokens,
    int MaxOutputTokens,
    bool SupportsThinking,
    bool SupportsNativeTools,
    bool SupportsVision = true,
    string? LocalFilePath = null,
    string? MmprojFilePath = null);

/// <summary>Reports live readiness and authentication state for a provider backend.</summary>
/// <param name="Kind">Provider backend type.</param>
/// <param name="IsAvailable">Whether the provider can currently accept requests.</param>
/// <param name="IsBusy">Whether a turn or operation is currently running on the provider.</param>
/// <param name="IsAuthenticated">Whether required credentials or browser sign-in are valid.</param>
/// <param name="Summary">Short status label suitable for status bars.</param>
/// <param name="Detail">Detailed diagnostic or remediation message.</param>
/// <param name="ErrorCode">Structured failure code when unavailable.</param>
public sealed record ProviderConnectionStatus(
    LlmProviderKind Kind,
    bool IsAvailable,
    bool IsBusy,
    bool IsAuthenticated,
    string Summary,
    string Detail,
    ProviderErrorCode ErrorCode = ProviderErrorCode.None);

/// <summary>Carries one streamed update emitted while executing a provider turn.</summary>
/// <param name="Kind">Event payload category.</param>
/// <param name="Text">Text delta or full snapshot text, when applicable.</param>
/// <param name="ToolCall">Tool invocation requested by the model, when applicable.</param>
/// <param name="InputTokens">Prompt token count for usage events.</param>
/// <param name="OutputTokens">Completion token count for usage events.</param>
/// <param name="CacheHitTokens">Cached prompt token count for usage events.</param>
/// <param name="ErrorCode">Structured provider error code for error events.</param>
/// <param name="ErrorMessage">Human-readable error description for error events.</param>
public sealed record ProviderStreamEvent(
    ProviderStreamEventKind Kind,
    string? Text = null,
    ToolCallRecord? ToolCall = null,
    int InputTokens = 0,
    int OutputTokens = 0,
    int CacheHitTokens = 0,
    ProviderErrorCode ErrorCode = ProviderErrorCode.None,
    string? ErrorMessage = null);

/// <summary>Bundles every input required to stream a single model turn.</summary>
/// <param name="Session">Target session containing transcript history and metadata.</param>
/// <param name="SystemPrompt">Compiled system prompt text for this turn.</param>
/// <param name="Tools">Tool declarations exposed to the model.</param>
/// <param name="ActiveModelId">Model identifier selected for this turn.</param>
/// <param name="ThinkingLevel">Requested reasoning depth.</param>
/// <param name="Temperature">Sampling temperature.</param>
/// <param name="MaxOutputTokens">Upper limit on generated output tokens.</param>
public sealed record ProviderTurnRequest(
    HarnessSession Session,
    string SystemPrompt,
    IReadOnlyList<ToolDefinition> Tools,
    string ActiveModelId,
    ThinkingLevel ThinkingLevel,
    double Temperature,
    int MaxOutputTokens);

/// <summary>Defines a desktop browser user-agent and Client Hints identity profile.</summary>
/// <param name="Id">Stable profile identifier.</param>
/// <param name="DisplayName">Display label presented in settings.</param>
/// <param name="UserAgent">HTTP User-Agent string reported to remote sites.</param>
/// <param name="Platform">Navigator platform value such as <c>Win32</c> or <c>MacIntel</c>.</param>
/// <param name="SecChUaJson">JSON array of brand/version pairs for Client Hints metadata.</param>
public sealed record BrowserIdentityProfile(
    string Id,
    string DisplayName,
    string UserAgent,
    string Platform,
    string SecChUaJson);

/// <summary>Captures the live state of an AI Studio browser session window.</summary>
/// <param name="IsInitialized">Whether the underlying browser engine is ready.</param>
/// <param name="IsAuthenticated">Whether a signed-in AI Studio session is active.</param>
/// <param name="CurrentUrl">Currently loaded page URL.</param>
/// <param name="IsWindowVisible">Whether the window is currently shown to the user.</param>
/// <param name="BrowserIdentityId">Identifier of the applied <see cref="BrowserIdentityProfile"/>.</param>
/// <param name="DiagnosticMessage">Human-readable diagnostic summary.</param>
public sealed record AiStudioBridgeStatus(
    bool IsInitialized,
    bool IsAuthenticated,
    string CurrentUrl,
    bool IsWindowVisible,
    string BrowserIdentityId,
    string DiagnosticMessage);

/// <summary>Describes the result of attaching disk files to an AI Studio prompt input.</summary>
/// <param name="Succeeded">Whether all requested files attached successfully.</param>
/// <param name="FilesAttachedCount">Number of files attached to the prompt.</param>
/// <param name="ErrorMessage">Error detail when <paramref name="Succeeded"/> is false.</param>
public sealed record AiStudioFileUploadResult(
    bool Succeeded,
    int FilesAttachedCount,
    string ErrorMessage);
