using System.Threading;
using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>Defines the backend contract implemented by AI Studio Web, Gemini API, and local llama.cpp providers.</summary>
public interface ILlmProvider
{
    /// <summary>Gets the provider backend classification.</summary>
    LlmProviderKind Kind { get; }

    /// <summary>Gets the stable provider identifier.</summary>
    string ProviderId { get; }

    /// <summary>Gets the user-facing provider name.</summary>
    string DisplayName { get; }

    /// <summary>Queries the provider readiness and authentication state.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Current provider connection status.</returns>
    Task<ProviderConnectionStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Returns the models currently offered by this provider.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Read-only list of selectable model descriptors.</returns>
    Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(CancellationToken ct = default);

    /// <summary>Synchronizes the active tool declarations with the provider for <paramref name="sessionId"/>.</summary>
    /// <param name="tools">Tool schemas to expose to the model.</param>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when tool synchronization finishes.</returns>
    Task SyncToolDeclarationsAsync(IReadOnlyList<ToolDefinition> tools, string sessionId, CancellationToken ct = default);

    /// <summary>Streams assistant text, reasoning, tool requests, usage, and terminal events for one model turn.</summary>
    /// <param name="request">Turn request inputs including transcript, prompt, tools, and model settings.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Asynchronous stream of provider events.</returns>
    IAsyncEnumerable<ProviderStreamEvent> StreamTurnAsync(ProviderTurnRequest request, CancellationToken ct = default);

    /// <summary>Cancels any in-flight generation turn belonging to <paramref name="sessionId"/>.</summary>
    /// <param name="sessionId">Target session identifier.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes once cancellation has been signaled.</returns>
    Task CancelActiveTurnAsync(string sessionId, CancellationToken ct = default);
}
