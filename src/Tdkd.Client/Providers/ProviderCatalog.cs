using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Providers;

/// <param name="Name">A name from <see cref="ProviderNames"/>.</param>
/// <param name="DefaultModel">Pinned version that is used when the caller names no model.</param>
internal sealed record BuiltInAdapter(string Name, string DefaultModel, IProviderAdapter Adapter);

/// <summary>Finds the adapter that speaks to a provider or to a declared endpoint.</summary>
internal static class ProviderCatalog
{
    /// <summary>
    /// Name of the one question in every request. Providers limit it to ASCII letters, digits, underscores and hyphens, and
    /// return the answer under it.
    /// </summary>
    public const string QuestionName = "answer";

    public static IReadOnlyList<BuiltInAdapter> BuiltIn { get; } =
    [
        new(ProviderNames.TypeSafe, TypeSafeAdapter.DefaultModel, new TypeSafeAdapter()),
        new(ProviderNames.OpenRouter, OpenRouterAdapter.DefaultModel, new OpenRouterAdapter()),
        new(ProviderNames.OpenAi, OpenAiAdapter.DefaultModel, new OpenAiAdapter()),
        new(ProviderNames.Gemini, GeminiAdapter.DefaultModel, new GeminiAdapter()),
        new(ProviderNames.VercelAiGateway, VercelAiGatewayAdapter.DefaultModel, new VercelAiGatewayAdapter()),
        new(ProviderNames.Cloudflare, CloudflareAdapter.DefaultModel, new CloudflareAdapter()),
    ];

    /// <summary>Returns null when the provider is not built in.</summary>
    public static BuiltInAdapter? FindBuiltIn(string name) => BuiltIn.FirstOrDefault(row => row.Name == name);

    /// <summary>
    /// Returns the provider that defined the format. A declared endpoint opens the path of that provider, so its adapter fits
    /// unchanged.
    /// </summary>
    public static BuiltInAdapter ForEndpoint(WireFormat format) => format switch
    {
        WireFormat.SystemOne => FindBuiltIn(ProviderNames.TypeSafe)!,
        WireFormat.OpenAiDecisions => FindBuiltIn(ProviderNames.OpenAi)!,
        WireFormat.GeminiDecisions => FindBuiltIn(ProviderNames.Gemini)!,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unknown wire format"),
    };
}
