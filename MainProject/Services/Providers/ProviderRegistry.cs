using MyCoolHarness.MainProject.DataModels;

namespace MyCoolHarness.MainProject.Services.Providers;

/// <summary>
/// Central registry exposing the three built-in <see cref="ILlmProvider"/> backends.
/// </summary>
public sealed class ProviderRegistry
{
    /// <summary>Shared singleton instance.</summary>
    public static readonly ProviderRegistry Shared = new();

    static readonly IReadOnlyList<ILlmProvider> Providers =
    [
        AiStudioWebProvider.Shared,
        GeminiApiProvider.Shared,
        LlamaCppProvider.Shared
    ];

    /// <summary>Returns all registered LLM provider instances.</summary>
    /// <returns>Ordered immutable list of providers.</returns>
    public IReadOnlyList<ILlmProvider> GetAllProviders() => Providers;

    /// <summary>Resolves the provider instance matching <paramref name="kind"/>.</summary>
    /// <param name="kind">Provider classification.</param>
    /// <returns>Matching <see cref="ILlmProvider"/> singleton.</returns>
    public ILlmProvider GetProvider(LlmProviderKind kind) =>
        kind switch
        {
            LlmProviderKind.AiStudioWeb => AiStudioWebProvider.Shared,
            LlmProviderKind.GeminiApi => GeminiApiProvider.Shared,
            LlmProviderKind.LlamaCpp => LlamaCppProvider.Shared,
            _ => AiStudioWebProvider.Shared
        };

    /// <summary>Resolves the provider instance matching a persisted provider identifier string.</summary>
    /// <param name="providerId">Identifier such as <c>AiStudioWeb</c>, <c>GeminiApi</c>, or <c>LlamaCpp</c>.</param>
    /// <returns>Matching <see cref="ILlmProvider"/> singleton, falling back to <see cref="AiStudioWebProvider.Shared"/> when unrecognized.</returns>
    public ILlmProvider GetProvider(string? providerId) =>
        Enum.TryParse(providerId, ignoreCase: true, out LlmProviderKind kind)
            ? GetProvider(kind)
            : AiStudioWebProvider.Shared;
}
