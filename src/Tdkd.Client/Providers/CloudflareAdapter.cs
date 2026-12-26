using System.Text.Json;
using Tdkd.Client.Decisions;
using Tdkd.Contracts;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Providers;

/// <summary>
/// Cloudflare Workers AI. Its path names the model, so this adapter serves one model only, and the path carries the account
/// id as a placeholder that the broker fills in.
/// </summary>
/// <remarks>
/// Written from the provider's documentation; not called with a real key yet. The documentation shows the answer itself as the
/// output of the model, while the REST API documents a <c>result</c> envelope around every output. Which of the two arrives is
/// not known, so both are read.
/// </remarks>
internal sealed class CloudflareAdapter(string question = ProviderCatalog.QuestionName) : IProviderAdapter
{
    public const string DefaultModel = "@cf/cloudflare/clef-2";

    // The body repeats the model without its namespace, and the API accepts no other value there.
    private const string ModelInBody = "clef-2";

    private const string Path =
        $"/client/v4/accounts/{RouteTemplate.AccountIdPlaceholder}/ai/run/{DefaultModel}";

    private const string DailyAllocationUsedUp = "3036";

    private readonly SystemOneWire _wire = new(SystemOneDialect.Standard, question);

    public UpstreamRequest BuildRequest(DecisionRequest request)
    {
        if (request.Model is { } model && FullIdOf(model) is null)
        {
            throw new ClientException(
                ExitCodes.NotAllowed, $"this version can use only the model {DefaultModel} on Cloudflare Workers AI")
            {
                Kind = FailureKind.ModelNotAllowed,
            };
        }

        ClefStateLimit.RequireFits(request);
        return new UpstreamRequest("POST", Path, _wire.WriteRequest(request, ModelInBody));
    }

    public DecisionAnswer ParseResponse(DecisionRequest request, AnswerSource source, ReadOnlySpan<byte> body)
    {
        var response = WireJson.ParseObject(body);
        var output = WireJson.Find(response, "result") is { ValueKind: JsonValueKind.Object } result ? result : response;
        return _wire.ReadResponse(request, source, DefaultModel, output);
    }

    public UpstreamErrorKind ReadError(JsonElement response) =>
        WireJson.Find(response, "errors") is { ValueKind: JsonValueKind.Array } errors
            && errors.EnumerateArray().Any(error => WireJson.FindCode(error, "code") == DailyAllocationUsedUp)
            ? UpstreamErrorKind.AccountLimit
            : UpstreamErrorKind.Other;

    public string? FullIdOf(string model) => model is DefaultModel or ModelInBody ? DefaultModel : null;
}
