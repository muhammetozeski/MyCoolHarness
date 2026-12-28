using System.Collections.Concurrent;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.Services.Providers;
using MyCoolHarness.MainProject.Services.State;
using MyCoolHarness.MainProject.Services.Tools;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Orchestrates end-to-end user turns: ephemeral log isolation, live system prompt compilation,
/// automatic context compaction, provider streaming with snapshot reconciliation, tool approvals,
/// multimodal tool outputs, single-turn locking, and session persistence.
/// </summary>
public sealed class AgentLoopService
{
    const bool IsLogEnabled = true;
    const int MaxToolIterationsPerTurn = 24;
    const int MaxSessionTitleLength = 48;
    const int ProviderCancelTimeoutSeconds = 5;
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
        if (string.IsNullOrWhiteSpace(sessionId)) return;
        if (!_activeTurns.TryGetValue(sessionId, out ActiveTurnContext? active)) return;

        active.TryCancel();
        using CancellationTokenSource cancelTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cancelTimeoutCts.CancelAfter(TimeSpan.FromSeconds(ProviderCancelTimeoutSeconds));
        await active.Provider.CancelActiveTurnAsync(sessionId, cancelTimeoutCts.Token).WaitAsync(cancelTimeoutCts.Token).ConfigureAwait(false);
    }

    async Task ExecuteTurnLoopAsync(
        HarnessSession session,
        string promptText,
        IReadOnlyList<AttachmentItem> attachments,
        Func<ToolCallRecord, Task<bool>>? approvalCallback,
        CancellationToken ct)
    {
        ILlmProvider provider = ProviderRegistry.Shared.GetProvider(session.ProviderKind);
        ActiveTurnContext activeContext = new(provider, CancellationTokenSource.CreateLinkedTokenSource(ct));
        if (!_activeTurns.TryAdd(session.Id, activeContext))
        {
            activeContext.Dispose();
            throw new InvalidOperationException($"A turn is already active for session '{session.Id}'.");
        }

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
            string activeModelId = ResolveActiveModelId(session);
            ChatMessage? lastAssistantMessage = null;
            bool reachedIterationLimit = false;

            for (int iteration = 0; iteration < MaxToolIterationsPerTurn; iteration++)
            {
                activeContext.Token.ThrowIfCancellationRequested();
                CompiledSystemPrompt compiledPrompt = CompileLiveSystemPrompt(session, promptText, activeModelId);
                ContextCompactor.CompactIfNeeded(
                    session,
                    compiledPrompt.FullText,
                    Settings.MaxContextTokens.Value,
                    Settings.CompactionTriggerRatio.Value);

                ProviderTurnRequest turnRequest = new(
                    session,
                    compiledPrompt.FullText,
                    enabledTools,
                    activeModelId,
                    session.ThinkingLevel,
                    Settings.Temperature.Value,
                    Settings.MaxOutputTokens.Value);

                (ChatMessage assistantMessage, List<ToolCallRecord> requestedCalls, bool hasError) =
                    await StreamSingleAssistantTurnAsync(session, provider, turnRequest, activeContext.Token).ConfigureAwait(false);
                lastAssistantMessage = assistantMessage;

                assistantMessage.IsStreaming = false;
                SaveAndNotify(session);

                if (hasError || requestedCalls.Count == 0) break;

                await ExecuteRequestedToolsAsync(session, requestedCalls, approvalCallback, activeContext.Token).ConfigureAwait(false);
                SaveAndNotify(session);

                if (iteration == MaxToolIterationsPerTurn - 1) reachedIterationLimit = true;
            }

            if (reachedIterationLimit) RecordIterationLimitReached(session, lastAssistantMessage);
        }
        catch (OperationCanceledException)
        {
            await TryCancelProviderAsync(provider, session.Id).ConfigureAwait(false);
            throw;
        }
        finally
        {
            foreach (ChatMessage msg in session.Messages)
            {
                if (msg.IsStreaming) msg.IsStreaming = false;
            }

            _activeTurns.TryRemove(new KeyValuePair<string, ActiveTurnContext>(session.Id, activeContext));
            activeContext.Dispose();
            HarnessWorkspaceStore.Shared.IsAgentBusy = false;
            SaveAndNotify(session);
        }
    }

    static void RecordIterationLimitReached(HarnessSession session, ChatMessage? lastAssistantMessage)
    {
        string limitMessage = $"Stopped after reaching the maximum tool iteration limit ({MaxToolIterationsPerTurn}).";
        if (lastAssistantMessage is not null)
        {
            lastAssistantMessage.ErrorMessage = string.IsNullOrWhiteSpace(lastAssistantMessage.ErrorMessage)
                ? limitMessage
                : $"{lastAssistantMessage.ErrorMessage}\n{limitMessage}";
        }

        HarnessWorkspaceStore.Shared.LastStatusBanner = limitMessage;
        Log($"[AgentLoop] {limitMessage} Session='{session.Id}'.", LogLevel.Warning, isRun: IsLogEnabled);
        SaveAndNotify(session);
    }

    static async Task TryCancelProviderAsync(ILlmProvider provider, string sessionId)
    {
        try
        {
            using CancellationTokenSource cancelCts = new(TimeSpan.FromSeconds(ProviderCancelTimeoutSeconds));
            await provider.CancelActiveTurnAsync(sessionId, cancelCts.Token).WaitAsync(cancelCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log($"[AgentLoop] Failed to notify provider cancellation for session '{sessionId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled);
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
            IAsyncEnumerator<ProviderStreamEvent> enumerator = provider.StreamTurnAsync(request, ct).GetAsyncEnumerator(ct);
            await using (enumerator.ConfigureAwait(false))
            {
                while (await enumerator.MoveNextAsync().AsTask().WaitAsync(ct).ConfigureAwait(false))
                {
                    ProviderStreamEvent ev = enumerator.Current;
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
                            assistantMessage.ErrorMessage = ev.ErrorCode == ProviderErrorCode.NotAuthenticated
                                ? Strings.ErrorNotAuthenticated
                                : string.IsNullOrWhiteSpace(ev.ErrorMessage) ? ev.ErrorCode.ToString() : ev.ErrorMessage;
                            HarnessWorkspaceStore.Shared.LastStatusBanner = assistantMessage.ErrorMessage;
                            hasError = true;
                            break;
                    }

                    HarnessWorkspaceStore.Shared.NotifyStateChanged();
                }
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
                bool approved = approvalCallback is not null && await approvalCallback(call).WaitAsync(ct).ConfigureAwait(false);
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
            ToolExecutionResult result = await ToolRegistry.Shared.ExecuteToolAsync(call.ToolName, call.ArgumentsJson, toolContext).WaitAsync(ct).ConfigureAwait(false);
            timer.Stop();

            string output = result.Output ?? string.Empty;
            string summary = result.Summary ?? string.Empty;
            call.ElapsedMs = timer.ElapsedMilliseconds;
            call.Status = ct.IsCancellationRequested ? ToolExecutionStatus.Canceled : result.Succeeded ? ToolExecutionStatus.Succeeded : ToolExecutionStatus.Failed;
            call.ResultSummary = summary;
            call.FullOutputLength = output.Length;
            call.IsTruncated = summary.Contains("(truncated)", StringComparison.OrdinalIgnoreCase);
            call.DiffBefore = result.DiffBefore;
            call.DiffAfter = result.DiffAfter;
            call.AffectedPath = result.AffectedPath;
            call.CheckpointId = result.CheckpointId;

            (List<AttachmentItem> inlineAttachments, string? imageWarning) = await MaterializeInlineImageAsync(session, call.ToolName, result, ct).ConfigureAwait(false);
            string payloadText = result.Succeeded ? output : $"ERROR: {result.ErrorMessage ?? output}";
            if (imageWarning is not null)
            {
                payloadText = string.IsNullOrEmpty(payloadText) ? $"WARNING: {imageWarning}" : $"{payloadText}\nWARNING: {imageWarning}";
                call.ResultSummary = string.IsNullOrWhiteSpace(call.ResultSummary) ? imageWarning : $"{call.ResultSummary} ({imageWarning})";
            }

            AppendToolResultMessage(session, call, payloadText, inlineAttachments);
            HarnessWorkspaceStore.Shared.NotifyStateChanged();
        }
    }

    static async Task<(List<AttachmentItem> Attachments, string? Warning)> MaterializeInlineImageAsync(
        HarnessSession session,
        string toolName,
        ToolExecutionResult result,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(result.InlineImageBase64)) return ([], null);

        try
        {
            byte[] imageBytes = Convert.FromBase64String(result.InlineImageBase64);
            string mimeType = string.IsNullOrWhiteSpace(result.InlineImageMimeType) ? "image/png" : result.InlineImageMimeType;
            string extension = mimeType.Contains("jpeg", StringComparison.OrdinalIgnoreCase) ? "jpg" : "png";
            AttachmentItem attachment = await SessionAttachmentService.Shared
                .AddAttachmentFromBytesAsync(session.Id, session.IsEphemeral, $"{toolName}.{extension}", imageBytes, mimeType)
                .WaitAsync(ct)
                .ConfigureAwait(false);
            return ([attachment], null);
        }
        catch (FormatException ex)
        {
            string warning = $"Invalid inline image Base64 from tool '{toolName}'; image attachment was omitted.";
            Log($"[AgentLoop] {warning} ({ex.Message})", LogLevel.Warning, isRun: IsLogEnabled);
            HarnessWorkspaceStore.Shared.LastStatusBanner = warning;
            return ([], warning);
        }
    }

    static void AppendToolResultMessage(HarnessSession session, ToolCallRecord call, string content, List<AttachmentItem> attachments) =>
        session.Messages.Add(new ChatMessage
        {
            Id = Guid.NewGuid().ToString("N"),
            Role = ChatRole.Tool,
            Content = content,
            ToolCalls = [call],
            Attachments = attachments,
            TimestampUtc = DateTimeOffset.UtcNow
        });

    static CompiledSystemPrompt CompileLiveSystemPrompt(HarnessSession session, string promptText, string activeModelId)
    {
        RuleCatalogSnapshot rules = RuleCatalogService.Shared.BuildSnapshot(session.WorkingDirectory);
        SkillCatalogSnapshot skills = SkillCatalogService.Shared.BuildSnapshot(session.WorkingDirectory);
        IReadOnlyList<SkillEntry> invokedSkills = SkillCatalogService.ExtractInvokedSkills(promptText, skills.ActiveSkills);
        string providerRule = session.ProviderKind == LlmProviderKind.AiStudioWeb ? AiStudioWebProvider.SingleToolCallRule : string.Empty;
        string environmentSummary = $"OS: Windows; Runtime: .NET {Environment.Version}; Provider: {session.ProviderKind}; Model: {activeModelId}";

        return SystemPromptBuilder.Compile(new SystemPromptInput(
            session.WorkingDirectory,
            rules,
            skills.ActiveSkills,
            invokedSkills,
            Settings.CustomSystemPrompt.Value,
            providerRule,
            environmentSummary));
    }

    static string ResolveActiveModelId(HarnessSession session) =>
        !string.IsNullOrWhiteSpace(session.ModelId)
            ? session.ModelId
            : !string.IsNullOrWhiteSpace(Settings.ActiveModelId.Value)
                ? Settings.ActiveModelId.Value
                : AppConstants.DefaultModelId;

    static void MaybeAssignSessionTitle(HarnessSession session, string promptText)
    {
        bool isDefaultTitle =
            string.IsNullOrWhiteSpace(session.Title) ||
            string.Equals(session.Title, DefaultSessionTitle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(session.Title, "Session", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(session.Title, Strings.SessionUntitled, StringComparison.OrdinalIgnoreCase);
        if (!isDefaultTitle || string.IsNullOrWhiteSpace(promptText)) return;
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
            string warning = $"Session could not be saved while vault is locked: {ex.Message}";
            Log($"[AgentLoop] {warning}", LogLevel.Warning, isRun: IsLogEnabled);
            HarnessWorkspaceStore.Shared.LastStatusBanner = warning;
        }

        HarnessWorkspaceStore.Shared.RefreshSessionSummaries();
    }

    sealed class ActiveTurnContext(ILlmProvider provider, CancellationTokenSource cts) : IDisposable
    {
        readonly Lock _gate = new();
        bool _disposed;

        /// <summary>Gets the LLM provider running this turn.</summary>
        public ILlmProvider Provider { get; } = provider;

        /// <summary>Gets the linked cancellation token for this turn.</summary>
        public CancellationToken Token => cts.Token;

        /// <summary>Signals cancellation when the context has not yet been disposed.</summary>
        public void TryCancel()
        {
            lock (_gate)
            {
                if (!_disposed) cts.Cancel();
            }
        }

        /// <summary>Marks the context disposed and releases the underlying cancellation token source.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                cts.Dispose();
            }
        }
    }
}
