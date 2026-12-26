using System.Text;
using System.Text.Json;
using Tdkd.Client.Decisions;
using Tdkd.Contracts;

namespace Tdkd.Client.Providers;

/// <summary>
/// The Clef models of Cloudflare read only the start of a state that is too long for them and answer without an error. Such an
/// answer is a judgment about another text than the one that was sent, so a request that may be cut is refused.
/// </summary>
/// <remarks>
/// The client has no tokenizer, so it counts one token for each byte. The tokenizers of these models build every token from at
/// least one byte, so a text never has more tokens than that: English has about a quarter as many, long numbers nearly as
/// many. The limits come from the model pages of Cloudflare and, for the two smaller models, from the "Limits" of
/// https://openrouter.ai/docs/guides/community/multimodal-decisions.md.
/// </remarks>
internal static class ClefStateLimit
{
    private const int Window = 65_536;
    private const int OmniWindow = 64_000;

    // OpenRouter found that "roughly the first 2,000 tokens" of the state are read, whatever the window is.
    private const int ShortState = 1_800;

    // The model reads the question and the options in a template, which takes about 600 bytes and 50 more for each option.
    private const int TemplateBytes = 1_024;
    private const int TemplateBytesPerOption = 64;

    /// <summary>Checks a request to the model that is fixed for Cloudflare Workers AI.</summary>
    /// <exception cref="ClientException">The provider could cut the state.</exception>
    public static void RequireFits(DecisionRequest request) => RequireRoom(request, RoomIn(Window, request));

    /// <summary>Checks a request only when OpenRouter passes it on to a Clef model.</summary>
    /// <exception cref="ClientException">The provider could cut the state.</exception>
    public static void RequireFitsThroughOpenRouter(DecisionRequest request, string model)
    {
        // "~" starts the name of a newest version, and ":" a variant of the same model.
        var name = model.TrimStart('~').Split(':')[0];
        if (name.StartsWith("cloudflare/clef", StringComparison.Ordinal))
        {
            RequireRoom(request, name switch
            {
                "cloudflare/clef-2" => RoomIn(Window, request),
                "cloudflare/clef-omni" => RoomIn(OmniWindow, request),
                _ => ShortState,
            });
        }
    }

    private static int RoomIn(int window, DecisionRequest request)
    {
        var options = request.Options ?? [];
        var taken = TemplateBytes + LengthAsJson(request.Question) + options.Sum(option =>
            TemplateBytesPerOption + LengthAsJson(option.Name) + LengthAsJson(option.Description ?? ""));
        return Math.Max(0, window - taken);
    }

    // The template holds the options as JSON, where a quote or a line end takes two bytes.
    private static int LengthAsJson(string text) => WireJson.Write(json => json.WriteStringValue(text)).Length;

    private static void RequireRoom(DecisionRequest request, int room)
    {
        var length = request.State.ValueKind == JsonValueKind.String
            ? Encoding.UTF8.GetByteCount(request.State.GetString()!)
            : WireJson.Write(request.State.WriteTo).Length;
        if (length > room)
        {
            throw new ClientException(
                ExitCodes.InvalidUsage,
                $"the state is {length} bytes long. The provider cuts off the end of a state that is too long for this model "
                + $"without an error, and by its documentation at most {room} bytes are sure to fit")
            {
                Kind = FailureKind.StateTooLong,
                Advice = "Shorten the state",
            };
        }
    }
}
