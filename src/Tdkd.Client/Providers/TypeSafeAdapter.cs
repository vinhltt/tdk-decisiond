using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>TypeSafe System One. Also serves declared endpoints of this format, which use the same path.</summary>
/// <remarks>Written from the provider's documentation; not called with a real key yet.</remarks>
internal sealed class TypeSafeAdapter(string question = ProviderCatalog.QuestionName) : IProviderAdapter
{
    public const string DefaultModel = "jev-1.16.0";

    private readonly SystemOneWire _wire = new(SystemOneDialect.Standard, question);

    public UpstreamRequest BuildRequest(DecisionRequest request) =>
        new("POST", "/v1/systemone", _wire.WriteRequest(request, ModelOf(request)));

    public DecisionAnswer ParseResponse(DecisionRequest request, AnswerSource source, ReadOnlySpan<byte> body) =>
        _wire.ReadResponse(request, source, ModelOf(request), WireJson.ParseObject(body));

    // The provider documents what each status means and no code for a refusal or for an account without credit.
    public UpstreamErrorKind ReadError(JsonElement response) => UpstreamErrorKind.Other;

    private static string ModelOf(DecisionRequest request) => request.Model ?? DefaultModel;
}
