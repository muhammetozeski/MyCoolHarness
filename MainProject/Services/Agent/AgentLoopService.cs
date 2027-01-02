using System.Collections.Concurrent;
using MyCoolHarness.MainProject.DataModels;
using MyCoolHarness.MainProject.Localization;
using MyCoolHarness.MainProject.Services.Platform;
using MyCoolHarness.MainProject.Services.Providers;
using MyCoolHarness.MainProject.Services.State;
using MyCoolHarness.MainProject.Services.Tools;
using MyCoolHarness.MainProject.Services.Transcript;

namespace MyCoolHarness.MainProject.Services.Agent;

/// <summary>
/// Orchestrates end-to-end user turns: ephemeral log isolation, live system prompt compilation,
/// automatic context compaction, provider streaming with snapshot reconciliation, tool approvals,
/// multimodal tool outputs, edit/regenerate/continue flows, single-turn locking, and session persistence.
/// </summary>
public sealed class AgentLoopService
{
    const bool IsLogEnabled = true;
    const int MaxToolIterationsPerTurn = 24;
    const int MaxSessionTitleLength = 48;
    const int ProviderCancelTimeoutSeconds = 5;
    const string DefaultSessionTitle = "New Session";
    const string ReadOnlyStatusBanner = "Session is locked as read-only.";
    const string ContinuePromptText = "Continue directly from where you stopped without repeating previous text.";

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
    public Task SendUserMessageAsync(
        HarnessSession session, string promptText, IReadOnlyList<AttachmentItem> attachments,
        Func<ToolCallRecord, Task<bool>>? approvalCallback = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (RejectIfReadOnly(session)) return Task.CompletedTask;

        string safePrompt = promptText ?? string.Empty;
        HarnessWorkspaceStore.Shared.RecordSentPrompt(safePrompt);
        return RunGuardedTurnAsync(session, nameof(SendUserMessageAsync), token =>
        {
            session.Messages.Add(new ChatMessage
            {
                Id = Guid.NewGuid().ToString("N"), Role = ChatRole.User, Content = safePrompt,
                Attachments = [.. attachments ?? []], TimestampUtc = DateTimeOffset.UtcNow
            });
            TranscriptSerializer.MaybeAssignSessionTitle(session, safePrompt, DefaultSessionTitle, Strings.SessionUntitled, MaxSessionTitleLength);
            SaveAndNotify(session);
            return RunAssistantLoopFromCurrentTranscriptAsync(session, safePrompt, approvalCallback, token);
        }, ct);
    }

    /// <summary>Edits an existing message, trims subsequent turns (optionally forking first), and runs a fresh assistant response.</summary>
    /// <param name="session">Source session containing the message to edit.</param>
    /// <param name="messageId">Identifier of the message being edited.</param>
    /// <param name="newContent">Updated message content.</param>
    /// <param name="forkFirst">When true, forks the session up to <paramref name="messageId"/> before applying the edit.</param>
    /// <param name="approvalCallback">Optional callback invoked when a tool requires explicit user approval.</param>
    /// <param name="ct">Caller cancellation token.</param>
    /// <returns>A task completing when the regenerated assistant turn finishes.</returns>
    public async Task EditAndResubmitAsync(
        HarnessSession session, string messageId, string newContent, bool forkFirst = false,
        Func<ToolCallRecord, Task<bool>>? approvalCallback = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (string.IsNullOrWhiteSpace(messageId) || (!forkFirst && RejectIfReadOnly(session))) return;

        int editIndex = TranscriptSerializer.FindMessageIndex(session, messageId);
        if (editIndex < 0) return;

        HarnessSession target = session;
        if (forkFirst)
        {
            HarnessSession? forked = await TranscriptStore.Shared.ForkSessionAsync(session.Id, upToMessageId: messageId, ct: ct).ConfigureAwait(false);
            if (forked is null || forked.Messages.Count == 0) return;
            target = HarnessWorkspaceStore.Shared.SelectSession(forked.Id) ?? forked;
            editIndex = target.Messages.Count - 1;
        }

        string safeContent = newContent ?? string.Empty;
        await RunGuardedTurnAsync(target, nameof(EditAndResubmitAsync), async token =>
        {
            target.Messages[editIndex].Content = safeContent;
            target.Messages[editIndex].EditedAtUtc = DateTimeOffset.UtcNow;
            if (editIndex + 1 < target.Messages.Count) target.Messages.RemoveRange(editIndex + 1, target.Messages.Count - editIndex - 1);
            await ResetAiStudioBranchIfNeededAsync(target).ConfigureAwait(false);
            SaveAndNotify(target);
            await RunAssistantLoopFromCurrentTranscriptAsync(target, safeContent, approvalCallback, token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Rewinds to the last user turn at or before <paramref name="messageId"/> and regenerates using the current provider/model selection.</summary>
    /// <param name="session">Target conversation session.</param>
    /// <param name="messageId">Target message identifier from which to regenerate.</param>
    /// <param name="approvalCallback">Optional callback invoked when a tool requires explicit user approval.</param>
    /// <param name="ct">Caller cancellation token.</param>
    /// <returns>A task completing when the regenerated assistant turn finishes.</returns>
    public Task RegenerateFromMessageAsync(
        HarnessSession session, string messageId, Func<ToolCallRecord, Task<bool>>? approvalCallback = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (string.IsNullOrWhiteSpace(messageId) || RejectIfReadOnly(session)) return Task.CompletedTask;

        int userIndex = TranscriptSerializer.FindMessageIndex(session, messageId);
        while (userIndex >= 0 && session.Messages[userIndex].Role != ChatRole.User) userIndex--;
        if (userIndex < 0) return Task.CompletedTask;

        return RunGuardedTurnAsync(session, nameof(RegenerateFromMessageAsync), async token =>
        {
            if (userIndex + 1 < session.Messages.Count) session.Messages.RemoveRange(userIndex + 1, session.Messages.Count - userIndex - 1);
            session.ProviderKind = HarnessWorkspaceStore.Shared.ActiveProviderKind;
            session.ModelId = HarnessWorkspaceStore.Shared.ActiveModelId;
            session.ThinkingLevel = HarnessWorkspaceStore.Shared.ActiveThinkingLevel;
            await ResetAiStudioBranchIfNeededAsync(session).ConfigureAwait(false);
            SaveAndNotify(session);
            await RunAssistantLoopFromCurrentTranscriptAsync(session, session.Messages[userIndex].Content, approvalCallback, token).ConfigureAwait(false);
        }, ct);
    }

    /// <summary>Appends a concise continuation prompt and asks the active provider to continue the interrupted response.</summary>
    /// <param name="session">Target conversation session.</param>
    /// <param name="approvalCallback">Optional callback invoked when a tool requires explicit user approval.</param>
    /// <param name="ct">Caller cancellation token.</param>
    /// <returns>A task completing when the continuation turn finishes.</returns>
    public Task ContinueAssistantTurnAsync(
        HarnessSession session, Func<ToolCallRecord, Task<bool>>? approvalCallback = null, CancellationToken ct = default) =>
        SendUserMessageAsync(session, ContinuePromptText, [], approvalCallback, ct);

    /// <summary>Updates a message's text content in place without invoking the provider.</summary>
    /// <param name="session">Target conversation session.</param>
    /// <param name="messageId">Message identifier to edit.</param>
    /// <param name="newContent">Replacement text content.</param>
    /// <returns>True when the message was found and updated; otherwise false.</returns>
    public bool UpdateMessageTextInPlace(HarnessSession session, string messageId, string newContent)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (RejectIfReadOnly(session)) return false;
        int index = TranscriptSerializer.FindMessageIndex(session, messageId);
        if (index < 0) return false;

        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        session.Messages[index].Content = newContent ?? string.Empty;
        session.Messages[index].EditedAtUtc = DateTimeOffset.UtcNow;
        SaveAndNotify(session);
        return true;
    }

    /// <summary>Deletes a message (and optionally all subsequent messages) while preserving assistant tool-call/tool-result pair consistency.</summary>
    /// <param name="session">Target conversation session.</param>
    /// <param name="messageId">Message identifier to remove.</param>
    /// <param name="deleteSubsequent">When true, deletes this message and every message after it.</param>
    /// <returns>True when the message was found and removed; otherwise false.</returns>
    public bool DeleteMessage(HarnessSession session, string messageId, bool deleteSubsequent = false)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (RejectIfReadOnly(session)) return false;
        int index = TranscriptSerializer.FindMessageIndex(session, messageId);
        if (index < 0) return false;

        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        if (deleteSubsequent) session.Messages.RemoveRange(index, session.Messages.Count - index);
        else TranscriptSerializer.RemoveMessageWithToolPairConsistency(session.Messages, index);

        if (session.AiStudioPromptUrl is not null)
        {
            session.AiStudioPromptUrl = null;
            _ = AiStudioBrowserBridge.CloseSessionWindowAsync(session.Id);
        }

        SaveAndNotify(session);
        return true;
    }

    /// <summary>Toggles the <see cref="ChatMessage.IsBookmarked"/> flag for a message and persists the change.</summary>
    /// <param name="session">Target conversation session.</param>
    /// <param name="messageId">Target message identifier.</param>
    /// <returns>True when the message was found and toggled; otherwise false.</returns>
    public bool ToggleMessageBookmark(HarnessSession session, string messageId) =>
        MutateMessageFlag(session, messageId, static msg => msg.IsBookmarked = !msg.IsBookmarked);

    /// <summary>Toggles the <see cref="ChatMessage.IsCollapsed"/> UI view flag for a message and persists the change.</summary>
    /// <param name="session">Target conversation session.</param>
    /// <param name="messageId">Target message identifier.</param>
    /// <returns>True when the message was found and toggled; otherwise false.</returns>
    public bool ToggleMessageCollapsed(HarnessSession session, string messageId) =>
        MutateMessageFlag(session, messageId, static msg => msg.IsCollapsed = !msg.IsCollapsed);

    /// <summary>Clears all messages from <paramref name="session"/> and resets any bound AI Studio web chat URL.</summary>
    /// <param name="session">Target conversation session.</param>
    /// <returns>True when cleared; false when the session is read-only.</returns>
    public bool ClearTranscript(HarnessSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (RejectIfReadOnly(session)) return false;

        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        session.Messages.Clear();
        session.AiStudioPromptUrl = null;
        _ = AiStudioBrowserBridge.CloseSessionWindowAsync(session.Id);
        SaveAndNotify(session);
        return true;
    }

    /// <summary>Cancels any active generation or tool loop running for <paramref name="sessionId"/> and signals its provider to abort.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="ct">Optional cancellation token for notifying the provider.</param>
    /// <returns>A task completing once local cancellation and provider abort signals have been issued.</returns>
    public async Task CancelActiveTurnAsync(string sessionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || !_activeTurns.TryGetValue(sessionId, out ActiveTurnContext? active)) return;
        active.TryCancel();
        using CancellationTokenSource cancelTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cancelTimeoutCts.CancelAfter(TimeSpan.FromSeconds(ProviderCancelTimeoutSeconds));
        await active.Provider.CancelActiveTurnAsync(sessionId, cancelTimeoutCts.Token).WaitAsync(cancelTimeoutCts.Token).ConfigureAwait(false);
    }

    /// <summary>Runs the iterative assistant streaming and tool-execution loop from the session's current transcript state.</summary>
    /// <param name="session">Target conversation session.</param>
    /// <param name="latestPromptForSkills">Prompt text inspected for slash/dollar skill invocations.</param>
    /// <param name="approvalCallback">Optional callback invoked when a tool requires explicit user approval.</param>
    /// <param name="ct">Caller cancellation token.</param>
    /// <returns>A task completing when the assistant finishes or reaches an error/iteration limit.</returns>
    internal async Task RunAssistantLoopFromCurrentTranscriptAsync(
        HarnessSession session, string latestPromptForSkills, Func<ToolCallRecord, Task<bool>>? approvalCallback, CancellationToken ct)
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
            IReadOnlyList<ToolDefinition> enabledTools = ToolRegistry.Shared.GetEnabledTools();
            string activeModelId = ResolveActiveModelId(session);
            ChatMessage? lastAssistantMessage = null;
            bool reachedLimit = false;

            for (int iteration = 0; iteration < MaxToolIterationsPerTurn; iteration++)
            {
                activeContext.Token.ThrowIfCancellationRequested();
                CompiledSystemPrompt compiledPrompt = CompileLiveSystemPrompt(session, latestPromptForSkills, activeModelId);
                ContextCompactor.CompactIfNeeded(session, compiledPrompt.FullText, Settings.MaxContextTokens.Value, Settings.CompactionTriggerRatio.Value);

                ProviderTurnRequest turnRequest = new(session, compiledPrompt.FullText, enabledTools, activeModelId, session.ThinkingLevel, Settings.Temperature.Value, Settings.MaxOutputTokens.Value);
                (ChatMessage assistantMessage, List<ToolCallRecord> requestedCalls, bool hasError) =
                    await StreamSingleAssistantTurnAsync(session, provider, turnRequest, activeContext.Token).ConfigureAwait(false);
                lastAssistantMessage = assistantMessage;
                assistantMessage.IsStreaming = false;
                SaveAndNotify(session);

                if (hasError || requestedCalls.Count == 0) break;
                await ExecuteRequestedToolsAsync(session, requestedCalls, approvalCallback, activeContext.Token).ConfigureAwait(false);
                SaveAndNotify(session);
                if (iteration == MaxToolIterationsPerTurn - 1) reachedLimit = true;
            }

            if (reachedLimit) RecordIterationLimitReached(session, lastAssistantMessage);
        }
        catch (OperationCanceledException)
        {
            await TryCancelProviderAsync(provider, session.Id).ConfigureAwait(false);
            throw;
        }
        finally
        {
            foreach (ChatMessage msg in session.Messages) { if (msg.IsStreaming) msg.IsStreaming = false; }
            _activeTurns.TryRemove(new KeyValuePair<string, ActiveTurnContext>(session.Id, activeContext));
            activeContext.Dispose();
            HarnessWorkspaceStore.Shared.IsAgentBusy = false;
            SaveAndNotify(session);
        }
    }

    static bool MutateMessageFlag(HarnessSession session, string messageId, Action<ChatMessage> mutator)
    {
        ArgumentNullException.ThrowIfNull(session);
        int index = TranscriptSerializer.FindMessageIndex(session, messageId);
        if (index < 0) return false;
        using IDisposable? scope = session.IsEphemeral ? BeginEphemeralScope() : null;
        mutator(session.Messages[index]);
        SaveAndNotify(session);
        return true;
    }

    static async Task RunGuardedTurnAsync(HarnessSession session, string operationName, Func<CancellationToken, Task> body, CancellationToken ct)
    {
        using IDisposable? ephemeralScope = session.IsEphemeral ? BeginEphemeralScope() : null;
        OperationResult<bool> outcome = await ExceptionBoundary.RunSafelyAsync(async token =>
        {
            await body(token).ConfigureAwait(false);
            return true;
        }, ct, operationName).ConfigureAwait(false);

        if (outcome.Status == OperationStatus.Canceled) HarnessWorkspaceStore.Shared.LastStatusBanner = "Turn canceled.";
        else if (!outcome.Succeeded && outcome.Error is not null)
        {
            Log($"[AgentLoop] Turn failed for session '{session.Id}': {outcome.Error.Message}", LogLevel.Error, isRun: IsLogEnabled);
            HarnessWorkspaceStore.Shared.LastStatusBanner = outcome.Error.Message;
        }
    }

    static bool RejectIfReadOnly(HarnessSession session)
    {
        if (!session.IsReadOnly) return false;
        HarnessWorkspaceStore.Shared.LastStatusBanner = ReadOnlyStatusBanner;
        Log($"[AgentLoop] Blocked mutation on read-only session '{session.Id}'.", LogLevel.Warning, isRun: IsLogEnabled);
        return true;
    }

    static async Task ResetAiStudioBranchIfNeededAsync(HarnessSession session)
    {
        if (session.ProviderKind != LlmProviderKind.AiStudioWeb && session.AiStudioPromptUrl is null) return;
        session.AiStudioPromptUrl = null;
        try { await AiStudioBrowserBridge.CloseSessionWindowAsync(session.Id).ConfigureAwait(false); }
        catch (Exception ex) { Log($"[AgentLoop] Failed closing AI Studio window during branch reset for '{session.Id}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); }
    }

    static void RecordIterationLimitReached(HarnessSession session, ChatMessage? lastAssistantMessage)
    {
        string limitMessage = $"Stopped after reaching the maximum tool iteration limit ({MaxToolIterationsPerTurn}).";
        if (lastAssistantMessage is not null)
            lastAssistantMessage.ErrorMessage = string.IsNullOrWhiteSpace(lastAssistantMessage.ErrorMessage) ? limitMessage : $"{lastAssistantMessage.ErrorMessage}\n{limitMessage}";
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
        catch (Exception ex) { Log($"[AgentLoop] Failed to notify provider cancellation for session '{sessionId}': {ex.Message}", LogLevel.Warning, isRun: IsLogEnabled); }
    }

    static async Task<(ChatMessage AssistantMessage, List<ToolCallRecord> RequestedCalls, bool HasError)> StreamSingleAssistantTurnAsync(
        HarnessSession session, ILlmProvider provider, ProviderTurnRequest request, CancellationToken ct)
    {
        Stopwatch turnWatch = Stopwatch.StartNew();
        ChatMessage assistantMessage = new()
        {
            Id = Guid.NewGuid().ToString("N"), Role = ChatRole.Assistant, ModelId = request.ActiveModelId,
            IsStreaming = true, TimestampUtc = DateTimeOffset.UtcNow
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
                        case ProviderStreamEventKind.ContentDelta: assistantMessage.Content += ev.Text ?? string.Empty; break;
                        case ProviderStreamEventKind.ThinkingDelta: assistantMessage.ThinkingContent += ev.Text ?? string.Empty; break;
                        case ProviderStreamEventKind.FullContentSnapshot: assistantMessage.Content = ev.Text ?? string.Empty; break;
                        case ProviderStreamEventKind.FullThinkingSnapshot: assistantMessage.ThinkingContent = ev.Text ?? string.Empty; break;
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
                                ? Strings.ErrorNotAuthenticated : string.IsNullOrWhiteSpace(ev.ErrorMessage) ? ev.ErrorCode.ToString() : ev.ErrorMessage;
                            HarnessWorkspaceStore.Shared.LastStatusBanner = assistantMessage.ErrorMessage;
                            hasError = true;
                            break;
                    }

                    HarnessWorkspaceStore.Shared.NotifyStateChanged();
                }
            }
        }
        catch (OperationCanceledException) { assistantMessage.ErrorMessage = "Canceled by user."; throw; }
        catch (Exception ex) { assistantMessage.ErrorMessage = ex.Message; HarnessWorkspaceStore.Shared.LastStatusBanner = ex.Message; hasError = true; }
        finally { turnWatch.Stop(); assistantMessage.ElapsedMs = turnWatch.ElapsedMilliseconds; }

        return (assistantMessage, requestedCalls, hasError);
    }

    static async Task ExecuteRequestedToolsAsync(
        HarnessSession session, List<ToolCallRecord> requestedCalls, Func<ToolCallRecord, Task<bool>>? approvalCallback, CancellationToken ct)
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
            (call.DiffBefore, call.DiffAfter, call.AffectedPath, call.CheckpointId) = (result.DiffBefore, result.DiffAfter, result.AffectedPath, result.CheckpointId);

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
        HarnessSession session, string toolName, ToolExecutionResult result, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(result.InlineImageBase64)) return ([], null);
        try
        {
            byte[] imageBytes = Convert.FromBase64String(result.InlineImageBase64);
            string mimeType = string.IsNullOrWhiteSpace(result.InlineImageMimeType) ? "image/png" : result.InlineImageMimeType;
            string ext = mimeType.Contains("jpeg", StringComparison.OrdinalIgnoreCase) ? "jpg" : "png";
            AttachmentItem attachment = await SessionAttachmentService.Shared
                .AddAttachmentFromBytesAsync(session.Id, session.IsEphemeral, $"{toolName}.{ext}", imageBytes, mimeType)
                .WaitAsync(ct).ConfigureAwait(false);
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
            Id = Guid.NewGuid().ToString("N"), Role = ChatRole.Tool, Content = content,
            ToolCalls = [call], Attachments = attachments, TimestampUtc = DateTimeOffset.UtcNow
        });

    static CompiledSystemPrompt CompileLiveSystemPrompt(HarnessSession session, string promptText, string activeModelId)
    {
        RuleCatalogSnapshot rules = RuleCatalogService.Shared.BuildSnapshot(session.WorkingDirectory);
        SkillCatalogSnapshot skills = SkillCatalogService.Shared.BuildSnapshot(session.WorkingDirectory);
        IReadOnlyList<SkillEntry> invokedSkills = SkillCatalogService.ExtractInvokedSkills(promptText, skills.ActiveSkills);
        string providerRule = session.ProviderKind == LlmProviderKind.AiStudioWeb ? AiStudioWebProvider.SingleToolCallRule : string.Empty;
        string env = $"OS: Windows; Runtime: .NET {Environment.Version}; Provider: {session.ProviderKind}; Model: {activeModelId}";
        string customPrompt = TranscriptSerializer.BuildEffectiveCustomPrompt(Settings.CustomSystemPrompt.Value, session);
        return SystemPromptBuilder.Compile(new SystemPromptInput(session.WorkingDirectory, rules, skills.ActiveSkills, invokedSkills, customPrompt, providerRule, env));
    }

    static string ResolveActiveModelId(HarnessSession session) =>
        !string.IsNullOrWhiteSpace(session.ModelId) ? session.ModelId
            : !string.IsNullOrWhiteSpace(Settings.ActiveModelId.Value) ? Settings.ActiveModelId.Value : AppConstants.DefaultModelId;

    static void SaveAndNotify(HarnessSession session)
    {
        try { TranscriptStore.Shared.SaveSession(session); }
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
        public void TryCancel() { lock (_gate) { if (!_disposed) cts.Cancel(); } }

        /// <summary>Marks the context disposed and releases the underlying cancellation token source.</summary>
        public void Dispose() { lock (_gate) { if (_disposed) return; _disposed = true; cts.Dispose(); } }
    }
}
