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

    [Theory]
    [InlineData("""{"errors":[{"code":"e"}],"error":{"type":"d","code":"c","metadata":{"error_type":"b","limit_source":"a"}}}""", "a")]
    [InlineData("""{"errors":[{"code":"e"}],"error":{"type":"d","code":"c","metadata":{"error_type":"b"}}}""", "b")]
    [InlineData("""{"errors":[{"code":"e"}],"error":{"type":"d","code":"c","metadata":{}}}""", "c")]
    [InlineData("""{"errors":[{"code":"e"}],"error":{"type":"d"}}""", "d")]
    [InlineData("""{"errors":[{"message":"sample"},{"code":"e"},{"code":"f"}],"error":"sample"}""", "e")]
    [InlineData("""{"error":{"code":403,"type":"permission_denied"}}""", "permission_denied")]
    [InlineData("""{"error":{"code":"403"},"errors":[{"code":403},{"code":10000}]}""", "10000")]
    [InlineData("""{"error":{"code":403}}""", null)]
    [InlineData("""{"error":{"code":1010}}""", "1010")]
    [InlineData("""{"error":{"code":"Not allowed: sample","type":"sample_type"}}""", "sample_type")]
    [InlineData("""{"error":{"code":"Sample"}}""", null)]
    [InlineData("""{"error":{"code":"sample-code"}}""", null)]
    [InlineData("""{"error":{"code":"s\u0061mple"}}""", null)]
    [InlineData("""{"error":{"code":""}}""", null)]
    [InlineData("""{"error":{"code":-1}}""", null)]
    [InlineData("""{"error":{"code":null,"type":true}}""", null)]
    [InlineData("""{"error":{"code":{"code":"sample"}}}""", null)]
    [InlineData("""{"error":{"message":"sample"}}""", null)]
    [InlineData("""{"error":"sample","errors":{"code":"sample"}}""", null)]
    [InlineData("""{"code":"sample"}""", null)]
    [InlineData("""{"error":{"\ud800":1}}""", null)]
    [InlineData("""["sample"]""", null)]
    [InlineData("sample", null)]
    [InlineData("", null)]
    public void The_code_of_an_error_is_the_first_one_that_looks_like_a_code(string body, string? code)
    {
        Assert.Equal(code, BodyInspector.ReadErrorCode(Encoding.UTF8.GetBytes(body), 403));
    }

    [Fact]
    public void A_code_has_at_most_64_characters()
    {
        Assert.Equal(new string('x', 64), Read(64));
        Assert.Null(Read(65));

        static string? Read(int length) => BodyInspector.ReadErrorCode(
            Encoding.UTF8.GetBytes($$$"""{"error":{"code":"{{{new string('x', length)}}}"}}"""), 403);
    }
}
