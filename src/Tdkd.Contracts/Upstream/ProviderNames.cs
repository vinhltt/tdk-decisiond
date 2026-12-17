namespace Tdkd.Contracts.Upstream;

/// <summary>Built-in provider names, as used in <c>--provider</c>. A declared endpoint may not reuse one.</summary>
public static class ProviderNames
{
    public const string TypeSafe = "typesafe";
    public const string OpenRouter = "openrouter";
    public const string OpenAi = "openai";
    public const string Gemini = "gemini";
    public const string VercelAiGateway = "vercel-ai-gateway";
    public const string Cloudflare = "cloudflare";

    public static IReadOnlyList<string> All { get; } = [TypeSafe, OpenRouter, OpenAi, Gemini, VercelAiGateway, Cloudflare];

    public static bool IsBuiltIn(string name) => All.Contains(name, StringComparer.OrdinalIgnoreCase);
}
