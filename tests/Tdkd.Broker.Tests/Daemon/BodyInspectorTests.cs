using System.Text;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Tests.Daemon;

public class BodyInspectorTests
{
    [Theory]
    [InlineData("""{"model":"sample-1"}""", 0, "sample-1")]
    [InlineData("""{"questions":{"model":{"type":"noul"}},"model":"sample/1"}""", 0, "sample/1")]
    [InlineData("""{"model":"s\u0061mple"}""", 0, "sample")]
    [InlineData("""{}""", 1, null)]
    [InlineData("""{"Model":"sample-1"}""", 2, null)]
    [InlineData("""{"model":"a","MODEL":"b"}""", 2, null)]
    [InlineData("""{"model":"a","\u004dodel":"b"}""", 2, null)]
    [InlineData("""{"input":{"model":"sample-1"}}""", 1, null)]
    [InlineData("""{"model":"a","model":"a"}""", 2, null)]
    [InlineData("""{"model":null}""", 2, null)]
    [InlineData("""{"model":7}""", 2, null)]
    [InlineData("""{"model":"sample-1"}{}""", 3, null)]
    [InlineData("""{"model":"sample-1",}""", 3, null)]
    [InlineData("""{"model":"sample-1" /* sample */}""", 3, null)]
    [InlineData("""{"model":"sample-1" """, 3, null)]
    [InlineData("""["sample-1"]""", 3, null)]
    [InlineData("\"sample-1\"", 3, null)]
    [InlineData("", 3, null)]
    public void The_model_is_the_one_text_property_at_the_top_of_the_body(string body, int lookup, string? model)
    {
        Assert.Equal(((ModelLookup)lookup, model), BodyInspector.ReadModel(Encoding.UTF8.GetBytes(body)));
    }

    [Theory]
    [InlineData(WireFormat.SystemOne, """{"usage":{"input_tokens":426,"output_tokens":73}}""", 426L)]
    [InlineData(WireFormat.OpenAiDecisions, """{"usage":{"input_tokens":12}}""", 12L)]
    [InlineData(WireFormat.GeminiDecisions, """{"usage":{"total_input_tokens":31,"input_tokens":1}}""", 31L)]
    [InlineData(WireFormat.SystemOne, """{"result":{"usage":{"input_tokens":5}},"success":true}""", 5L)]
    [InlineData(WireFormat.GeminiDecisions, """{"result":{"usage":{"total_input_tokens":6}}}""", 6L)]
    [InlineData(WireFormat.SystemOne, """{"usage":{"input_tokens":3},"result":{"usage":{"input_tokens":9}}}""", 3L)]
    [InlineData(WireFormat.SystemOne, """{"usage":{"input_tokens":0}}""", 0L)]
    [InlineData(WireFormat.SystemOne, """{"usage":{"total_input_tokens":31}}""", null)]
    [InlineData(WireFormat.SystemOne, """{"usage":{"input_tokens":1.5}}""", null)]
    [InlineData(WireFormat.SystemOne, """{"usage":{"input_tokens":-1}}""", null)]
    [InlineData(WireFormat.SystemOne, """{"usage":{"input_tokens":"7"}}""", null)]
    [InlineData(WireFormat.SystemOne, """{"usage":7}""", null)]
    [InlineData(WireFormat.SystemOne, """{"result":[{"usage":{"input_tokens":5}}]}""", null)]
    [InlineData(WireFormat.SystemOne, """{"answers":{}}""", null)]
    [InlineData(WireFormat.SystemOne, """[1]""", null)]
    [InlineData(WireFormat.SystemOne, "sample", null)]
    [InlineData(WireFormat.SystemOne, "", null)]
    public void Input_tokens_are_read_plain_or_wrapped_and_otherwise_unknown(WireFormat format, string body, long? tokens)
    {
        Assert.Equal(tokens, BodyInspector.ReadInputTokens(format, Encoding.UTF8.GetBytes(body)));
    }
}
