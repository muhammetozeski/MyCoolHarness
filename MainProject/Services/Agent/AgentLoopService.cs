using System.Collections.Concurrent;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Services.Providers;
using MyCoolHarness.MainProject.Services.State;
using MyCoolHarness.MainProject.Services.Tools;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Orchestrates end-to-end user turns: ephemeral log isolation, live system prompt compilation,
/// automatic context compaction, provider streaming with full-snapshot reconciliation, tool approvals,
/// multimodal tool outputs, and session persistence.
/// </summary>
public sealed class AgentLoopService
{
    const bool IsLogEnabled = true;
    const int MaxToolIterationsPerTurn = 24;
    const int MaxSessionTitleLength = 48;
    const string DefaultSessionTitle = "New Session";

    /// <summary>Shared singleton instance.</summary>
    public static readonly AgentLoopService Shared = new();

    readonly ConcurrentDictionary<string, ActiveTurnContext> _activeTurns = new(StringComparer.Ordinal);

    /// <summary>Executes one full user prompt turn (including iterative tool calls) against the session's active provider.</summary>
    /// <param name="session">Target persistent or ephemeral conversation session.</param>
    /// <param name="promptText">User prompt text submitted from the composer.</param>
    /// <param name="attachments">Attachments attached to this user message.</param>
    /// <param name="approvalCallback">Optional callback invoked when a tool requires explicit user approval.</param>
    /// <param name="ct">Caller cancellation token.</param>
    /// <returns>A task completing when the final response, cancellation, or error has been recorded.</returns>
    public async Task SendUserMessageAsync(
        HarnessSession session,
        string promptText,
        IReadOnlyList<AttachmentItem> attachments,
        Func<ToolCallRecord, Task<bool>>? approvalCallback = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        using IDisposable? ephemeralScope = session.IsEphemeral ? BeginEphemeralScope() : null;

        OperationResult<bool> outcome = await ExceptionBoundary.RunSafelyAsync(
            async boundaryToken =>
            {
                await ExecuteTurnLoopAsync(session, promptText ?? string.Empty, attachments ?? [], approvalCallback, boundaryToken).ConfigureAwait(false);
                return true;
            },
            ct,
            nameof(SendUserMessageAsync)).ConfigureAwait(false);

        if (outcome.Status == OperationStatus.Canceled)
        {
            await CancelActiveTurnAsync(session.Id, CancellationToken.None).ConfigureAwait(false);
            HarnessWorkspaceStore.Shared.LastStatusBanner = "Turn canceled.";
        }
        else if (!outcome.Succeeded && outcome.Error is not null)
        {
            Log($"[AgentLoop] Turn failed for session '{session.Id}': {outcome.Error.Message}", LogLevel.Error, isRun: IsLogEnabled);
            HarnessWorkspaceStore.Shared.LastStatusBanner = outcome.Error.Message;
        }
    }

    /// <summary>Cancels any active generation or tool loop running for <paramref name="sessionId"/> and signals its provider to abort.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="ct">Optional cancellation token for notifying the provider.</param>
    /// <returns>A task completing once local cancellation and provider abort signals have been issued.</returns>
    public async Task CancelActiveTurnAsync(string sessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        if (_activeTurns.TryGetValue(sessionId, out ActiveTurnContext? active))
        {
            active.Cts.Cancel();
            await active.Provider.CancelActiveTurnAsync(sessionId, ct).ConfigureAwait(false);
        }
    }

    async Task ExecuteTurnLoopAsync(
        HarnessSession session,
        string promptText,
        IReadOnlyList<AttachmentItem> attachments,
        Func<ToolCallRecord, Task<bool>>? approvalCallback,
        CancellationToken ct)
    {
        ILlmProvider provider = ProviderRegistry.Shared.GetProvider(session.ProviderKind);
        using CancellationTokenSource turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ActiveTurnContext activeContext = new(provider, turnCts);
        _activeTurns[session.Id] = activeContext;
        HarnessWorkspaceStore.Shared.IsAgentBusy = true;

        try
        {
            ChatMessage userMessage = new()
            {
                Id = Guid.NewGuid().ToString("N"),
                Role = ChatRole.User,
                Content = promptText,
                Attachments = [.. attachments],
                TimestampUtc = DateTimeOffset.UtcNow
            };
            session.Messages.Add(userMessage);
            MaybeAssignSessionTitle(session, promptText);
            SaveAndNotify(session);

            IReadOnlyList<ToolDefinition> enabledTools = ToolRegistry.Shared.GetEnabledTools();

            for (int iteration = 0; iteration < MaxToolIterationsPerTurn; iteration++)
            {
                turnCts.Token.ThrowIfCancellationRequested();
                CompiledSystemPrompt compiledPrompt = CompileLiveSystemPrompt(session, promptText);
                ContextCompactor.CompactIfNeeded(
                    session,
                    compiledPrompt.FullText,
                    Settings.MaxContextTokens.Value,
                    Settings.CompactionTriggerRatio.Value);

                ProviderTurnRequest turnRequest = new(
                    session,
                    compiledPrompt.FullText,
                    enabledTools,
                    string.IsNullOrWhiteSpace(session.ModelId) ? Settings.ActiveModelId.Value : session.ModelId,
                    session.ThinkingLevel,
                    Settings.Temperature.Value,
                    Settings.MaxOutputTokens.Value);

                (ChatMessage assistantMessage, List<ToolCallRecord> requestedCalls, bool hasError) =
                    await StreamSingleAssistantTurnAsync(session, provider, turnRequest, turnCts.Token).ConfigureAwait(false);

                assistantMessage.IsStreaming = false;
                SaveAndNotify(session);

                if (hasError || requestedCalls.Count == 0)
                {
                    break;
                }

                await ExecuteRequestedToolsAsync(session, requestedCalls, approvalCallback, turnCts.Token).ConfigureAwait(false);
                SaveAndNotify(session);
            }
        }
        finally
        {
            foreach (ChatMessage msg in session.Messages)
            {
                if (msg.IsStreaming)
                {
                    msg.IsStreaming = false;
                }
            }

            _activeTurns.TryRemove(session.Id, out _);
            HarnessWorkspaceStore.Shared.IsAgentBusy = false;
            SaveAndNotify(session);
        }
    }

    static async Task<(ChatMessage AssistantMessage, List<ToolCallRecord> RequestedCalls, bool HasError)> StreamSingleAssistantTurnAsync(
        HarnessSession session,
        ILlmProvider provider,
        ProviderTurnRequest request,
        CancellationToken ct)
    {
        ChatMessage assistantMessage = new()
        {
            Id = Guid.NewGuid().ToString("N"),
            Role = ChatRole.Assistant,
            IsStreaming = true,
            TimestampUtc = DateTimeOffset.UtcNow
        };
        session.Messages.Add(assistantMessage);
        HarnessWorkspaceStore.Shared.NotifyStateChanged();

        List<ToolCallRecord> requestedCalls = [];
        bool hasError = false;

        try
        {
            await foreach (ProviderStreamEvent ev in provider.StreamTurnAsync(request, ct).ConfigureAwait(false))
            {
                switch (ev.Kind)
                {
                    case ProviderStreamEventKind.ContentDelta:
                        assistantMessage.Content += ev.Text ?? string.Empty;
                        break;
                    case ProviderStreamEventKind.ThinkingDelta:
                        assistantMessage.ThinkingContent += ev.Text ?? string.Empty;
                        break;
                    case ProviderStreamEventKind.FullContentSnapshot:
                        assistantMessage.Content = ev.Text ?? string.Empty;
                        break;
                    case ProviderStreamEventKind.FullThinkingSnapshot:
                        assistantMessage.ThinkingContent = ev.Text ?? string.Empty;
                        break;
                    case ProviderStreamEventKind.ToolCallRequested when ev.ToolCall is not null:
                        requestedCalls.Add(ev.ToolCall);
                        assistantMessage.ToolCalls.Add(ev.ToolCall);
                        break;
                    case ProviderStreamEventKind.Usage:
                        assistantMessage.InputTokens = ev.InputTokens;
                        assistantMessage.OutputTokens = ev.OutputTokens;
                        assistantMessage.CacheHitTokens = ev.CacheHitTokens;
                        break;
                    case ProviderStreamEventKind.Error:
                        assistantMessage.ErrorMessage = string.IsNullOrWhiteSpace(ev.ErrorMessage) ? ev.ErrorCode.ToString() : ev.ErrorMessage;
                        HarnessWorkspaceStore.Shared.LastStatusBanner = assistantMessage.ErrorMessage;
                        hasError = true;
                        break;
                }

                HarnessWorkspaceStore.Shared.NotifyStateChanged();
            }
        }
        catch (OperationCanceledException)
        {
            assistantMessage.ErrorMessage = "Canceled by user.";
            throw;
        }
        catch (Exception ex)
        {
            assistantMessage.ErrorMessage = ex.Message;
            HarnessWorkspaceStore.Shared.LastStatusBanner = ex.Message;
            hasError = true;
        }

        return (assistantMessage, requestedCalls, hasError);
    }

    static async Task ExecuteRequestedToolsAsync(
        HarnessSession session,
        List<ToolCallRecord> requestedCalls,
        Func<ToolCallRecord, Task<bool>>? approvalCallback,
        CancellationToken ct)
    {
        foreach (ToolCallRecord call in requestedCalls)
        {
            ct.ThrowIfCancellationRequested();
            if (ToolRegistry.Shared.RequiresConfirmation(call.ToolName))
            {
                bool approved = approvalCallback is not null && await approvalCallback(call).ConfigureAwait(false);
                if (!approved)
                {
                    call.Status = ToolExecutionStatus.Denied;
                    call.ResultSummary = "Denied by user.";
                    AppendToolResultMessage(session, call, "Tool execution was denied by the user.", []);
                    continue;
                }
            }

            call.Status = ToolExecutionStatus.Running;
            HarnessWorkspaceStore.Shared.NotifyStateChanged();

            Stopwatch timer = Stopwatch.StartNew();
            ToolExecutionContext toolContext = new(session.Id, session.WorkingDirectory, session.IsEphemeral, ct);
            ToolExecutionResult result = await ToolRegistry.Shared.ExecuteToolAsync(call.ToolName, call.ArgumentsJson, toolContext).ConfigureAwait(false);
            timer.Stop();

            call.ElapsedMs = timer.ElapsedMilliseconds;
            call.Status = ct.IsCancellationRequested ? ToolExecutionStatus.Canceled : result.Succeeded ? ToolExecutionStatus.Succeeded : ToolExecutionStatus.Failed;
            call.ResultSummary = result.Summary;
            call.FullOutputLength = result.Output.Length;
            call.IsTruncated = result.Summary.Contains("(truncated)", StringComparison.OrdinalIgnoreCase);
            call.DiffBefore = result.DiffBefore;
            call.DiffAfter = result.DiffAfter;
            call.AffectedPath = result.AffectedPath;
            call.CheckpointId = result.CheckpointId;

            List<AttachmentItem> inlineAttachments = await MaterializeInlineImageAsync(session, call.ToolName, result).ConfigureAwait(false);
            string payloadText = result.Succeeded ? result.Output : $"ERROR: {result.ErrorMessage ?? result.Output}";
            AppendToolResultMessage(session, call, payloadText, inlineAttachments);
            HarnessWorkspaceStore.Shared.NotifyStateChanged();
        }
    }

    static async Task<List<AttachmentItem>> MaterializeInlineImageAsync(HarnessSession session, string toolName, ToolExecutionResult result)
    {
        if (string.IsNullOrWhiteSpace(result.InlineImageBase64))
        {
            return [];
        }

        try
        {
            byte[] imageBytes = Convert.FromBase64String(result.InlineImageBase64);
            string mimeType = string.IsNullOrWhiteSpace(result.InlineImageMimeType) ? "image/png" : result.InlineImageMimeType;
            string extension = mimeType.Contains("jpeg", StringComparison.OrdinalIgnoreCase) ? "jpg" : "png";
            AttachmentItem attachment = await SessionAttachmentService.Shared
                .AddAttachmentFromBytesAsync(session.Id, session.IsEphemeral, $"{toolName}.{extension}", imageBytes, mimeType)
                .ConfigureAwait(false);
            return [attachment];
        }
        catch (FormatException ex)
        {
            Log($"[AgentLoop] Invalid inline image Base64 from tool '{toolName}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
            return [];
        }
    }

    static void AppendToolResultMessage(HarnessSession session, ToolCallRecord call, string content, List<AttachmentItem> attachments)
    {
        session.Messages.Add(new ChatMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            Role = ChatRole.Tool,
            Content = content,
            ToolCalls = [call],
            Attachments = attachments,
            TimestampUtc = DateTimeOffset.UtcNow
        });
    }

    static CompiledSystemPrompt CompileLiveSystemPrompt(HarnessSession session, string promptText)
    {
        RuleCatalogSnapshot rules = RuleCatalogService.Shared.BuildSnapshot(session.WorkingDirectory);
        SkillCatalogSnapshot skills = SkillCatalogService.Shared.BuildSnapshot(session.WorkingDirectory);
        IReadOnlyList<SkillEntry> invokedSkills = SkillCatalogService.ExtractInvokedSkills(promptText, skills.ActiveSkills);
        string providerRule = session.ProviderKind == LlmProviderKind.AiStudioWeb ? AiStudioWebProvider.SingleToolCallRule : string.Empty;
        string environmentSummary = $"OS: Windows; Runtime: .NET {Environment.Version}; Provider: {session.ProviderKind}; Model: {session.ModelId}";

        SystemPromptInput input = new(
            session.WorkingDirectory,
            rules,
            skills.ActiveSkills,
            invokedSkills,
            Settings.CustomSystemPrompt.Value,
            providerRule,
            environmentSummary);
        return SystemPromptBuilder.Compile(input);
    }

    static void MaybeAssignSessionTitle(HarnessSession session, string promptText)
    {
        if (!string.Equals(session.Title, DefaultSessionTitle, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(promptText))
        {
            return;
        }

        string singleLine = promptText.Replace("\r", " ").Replace("\n", " ").Trim();
        session.Title = singleLine.Length <= MaxSessionTitleLength ? singleLine : singleLine[..MaxSessionTitleLength] + "...";
    }

    static void SaveAndNotify(HarnessSession session)
    {
        try
        {
            TranscriptStore.Shared.SaveSession(session);
        }
        catch (InvalidOperationException ex)
        {
            Log($"[AgentLoop] Deferred save while vault is locked: {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
        }

        HarnessWorkspaceStore.Shared.NotifyStateChanged();
    }

    sealed record ActiveTurnContext(ILlmProvider Provider, CancellationTokenSource Cts);
}
