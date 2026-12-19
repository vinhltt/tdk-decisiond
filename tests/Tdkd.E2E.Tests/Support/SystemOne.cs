using System.Text.Json;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Support;

/// <summary>Answers of an upstream that speaks the <c>systemone</c> format.</summary>
internal static class SystemOne
{
    public const int InputTokens = 12;

    /// <summary>The answer to a yes or no question.</summary>
    public static FakeResponse Noul(double probability = 0.9) => new(200, JsonSerializer.Serialize(new
    {
        model = "sample-model-1",
        answers = new { answer = new { type = "noul", noul = probability } },
        usage = new { input_tokens = InputTokens, output_tokens = 3 },
    }));

    public static async Task<FakeUpstream> StartAsync()
    {
        var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => Noul();
        return upstream;
    }
}
