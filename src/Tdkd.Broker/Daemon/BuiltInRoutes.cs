using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Daemon;

/// <summary>How far a row of the built-in route table was checked.</summary>
internal enum RouteCheck
{
    /// <summary>Taken from the provider's documentation; no call was made with a real key yet.</summary>
    AwaitingLiveCall,

    /// <summary>A call with a real key succeeded.</summary>
    LiveCall,
}

/// <summary>Where a provider's key may go, and nowhere else.</summary>
/// <param name="Format">Tells the broker where the body holds the model and the token usage.</param>
internal sealed record BuiltInProvider(
    string Name,
    RouteCheck Check,
    UpstreamOrigin Origin,
    AuthHeader Auth,
    WireFormat Format,
    IReadOnlyList<RouteTemplate> Routes);

/// <summary>
/// The routes compiled into the broker. Method and path are matched as exact strings, and a key is sent only to the origin
/// in its own row.
/// </summary>
internal static class BuiltInRoutes
{
    public static IReadOnlyList<BuiltInProvider> Providers { get; } =
    [
        // Answers 403, not the documented 401, when the key is missing.
        new(ProviderNames.TypeSafe, RouteCheck.AwaitingLiveCall,
            UpstreamOrigin.Parse("https://api.typesafe.ai"), AuthHeader.Bearer, WireFormat.SystemOne,
            [new("POST", "/v1/systemone"), new("GET", "/v1/models")]),

        new(ProviderNames.OpenRouter, RouteCheck.LiveCall,
            UpstreamOrigin.Parse("https://openrouter.ai"), AuthHeader.Bearer, WireFormat.SystemOne,
            [new("POST", "/api/v1/decisions")]),

        new(ProviderNames.OpenAi, RouteCheck.AwaitingLiveCall,
            UpstreamOrigin.Parse("https://api.openai.com"), AuthHeader.Bearer, WireFormat.OpenAiDecisions,
            [new("POST", "/v1/decisions")]),

        new(ProviderNames.Gemini, RouteCheck.AwaitingLiveCall,
            UpstreamOrigin.Parse("https://generativelanguage.googleapis.com"), new AuthHeader("x-goog-api-key", null),
            WireFormat.GeminiDecisions,
            [new("POST", "/v1beta/decisions")]),

        new(ProviderNames.VercelAiGateway, RouteCheck.AwaitingLiveCall,
            UpstreamOrigin.Parse("https://ai-gateway.vercel.sh"), AuthHeader.Bearer, WireFormat.OpenAiDecisions,
            [new("POST", "/v1/decisions")]),

        new(ProviderNames.Cloudflare, RouteCheck.AwaitingLiveCall,
            UpstreamOrigin.Parse("https://api.cloudflare.com"), AuthHeader.Bearer, WireFormat.SystemOne,
            [new("POST", "/client/v4/accounts/{account_id}/ai/run/@cf/cloudflare/clef-2", "@cf/cloudflare/clef-2")]),
    ];

    /// <summary>Returns the row of a provider, or null when the name is not built in.</summary>
    public static BuiltInProvider? Find(string provider) => Providers.FirstOrDefault(row => row.Name == provider);
}
