using System.Text.Json.Nodes;
using Tdkd.Client.Decisions;
using Tdkd.Client.Providers;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Tests.Providers;

/// <summary>
/// With a list of models, the broker refuses a body that has a field it does not know. So it has to know every field that the
/// client writes, and no more than those.
/// </summary>
public class RequestFieldTests
{
    private static readonly DecisionRequest[] EveryKind =
    [
        Requests.Noul(),
        Requests.Noul(model: "@cf/cloudflare/clef-2"),
        Requests.Noul() with { State = Requests.Json("""{"plan":["a",1,null]}""") },
        Requests.Choice("Sample?", "sample", new("a", "When it is a"), new("b")),
        Requests.Score("Sample?", "sample", new("low", "Can wait"), new("high")),
    ];

    [Theory]
    [InlineData(ProviderNames.TypeSafe, WireFormat.SystemOne)]
    [InlineData(ProviderNames.OpenRouter, WireFormat.SystemOne)]
    [InlineData(ProviderNames.OpenAi, WireFormat.OpenAiDecisions)]
    [InlineData(ProviderNames.Gemini, WireFormat.GeminiDecisions)]
    [InlineData(ProviderNames.VercelAiGateway, WireFormat.OpenAiDecisions)]
    [InlineData(ProviderNames.Cloudflare, WireFormat.SystemOne)]
    public void The_broker_knows_exactly_the_fields_of_a_provider(string provider, WireFormat format) =>
        AssertFields(format, ProviderCatalog.FindBuiltIn(provider)!.Adapter);

    [Theory]
    [InlineData(WireFormat.SystemOne)]
    [InlineData(WireFormat.OpenAiDecisions)]
    [InlineData(WireFormat.GeminiDecisions)]
    public void The_broker_knows_exactly_the_fields_of_a_declared_endpoint(WireFormat format) =>
        AssertFields(format, ProviderCatalog.ForEndpoint(format).Adapter);

    private static void AssertFields(WireFormat format, IProviderAdapter adapter) => Assert.All(EveryKind, request => Assert.Equal(
        WireFormats.RequestFields(format).Order(),
        JsonNode.Parse(adapter.BuildRequest(request).Body.Span)!.AsObject().Select(field => field.Key).Order()));
}
