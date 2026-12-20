using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>An answer repeats the key with escapes, inside something that is not one valid JSON value.</summary>
public sealed class RepeatedKeyTests
{
    public RepeatedKeyTests() => BrokerWorld.RequireSystem();

    /// <summary>KEY stands for the key with one escaped character, and NESTED for the same inside a text inside a text.</summary>
    public static TheoryData<string, string> Answers => new()
    {
        { "valid JSON", """{"error":"bad key KEY"}""" },
        { "byte order mark", "\ufeff" + """{"error":"bad key KEY"}""" },
        { "half a surrogate pair before it", """{"input":"\ud800","error":"bad key KEY"}""" },
        { "half a surrogate pair right before it", """{"error":"\ud800KEY"}""" },
        { "server-sent events", "data: {\"error\":\"bad key KEY\"}\n\n" },
        { "two values", "{\"a\":1}\n{\"error\":\"bad key KEY\"}\n" },
        { "trailing comma", """{"a":[1,],"error":"bad key KEY"}""" },
        { "deeply nested", new string('[', 70) + "\"bad key KEY\"" + new string(']', 70) },
        { "cut off", """{"error":"bad key KEY""" },
        { "no JSON", "bad key KEY" },
        { "JSON in a text", """{"error":"{\"message\":\"bad key NESTED\"}"}""" },
        { "JSON in a text after half a surrogate pair", """{"input":"\udc00","error":"{\"message\":\"bad key NESTED\"}"}""" },
    };

    [Theory]
    [MemberData(nameof(Answers))]
    public async Task The_answer_is_withheld(string what, string answer)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var escaped = $"\\u{(int)world.Key.Value[0]:x4}{world.Key.Value[1..]}";
        upstream.Respond = _ => new FakeResponse(
            400,
            answer.Replace("KEY", escaped, StringComparison.Ordinal).Replace("NESTED", $@"\{escaped}", StringComparison.Ordinal));
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var got = await broker.ForwardAsync();

        Assert.False(world.Key.IsIn(got.Everything), $"The key reached the client: {what}");
        Assert.Equal((502, BrokerErrorCodes.UpstreamResponseWithheld), (got.Status, got.Error));
    }
}
