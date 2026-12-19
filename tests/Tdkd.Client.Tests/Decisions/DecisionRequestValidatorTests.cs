using Tdkd.Client.Decisions;
using Tdkd.Contracts;

namespace Tdkd.Client.Tests.Decisions;

public class DecisionRequestValidatorTests
{
    [Theory]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"text"}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":{"a":""},"options":[]}""")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":["a"],"options":[{"name":"a"},{"name":"A"}]}""")]
    [InlineData("""{"kind":"score","question":"Sample?","state":"text","options":[{"name":"low"},{"name":"high"}],"model":"sample"}""")]
    public void Accepts_a_complete_request(string json)
    {
        DecisionRequestValidator.Validate(RequestInput.ParseRequest(json));
    }

    [Theory]
    [InlineData("""{"kind":"noul","question":" ","state":"text"}""", "question")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":""}""", "state")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":null}""", "state")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":1}""", "state")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":{}}""", "empty")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":[]}""", "empty")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":{"a":["\ud800"]}}""", "Unicode")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"a","state":"b"}""", "state")]
    [InlineData("""{"kind":0,"question":"Sample?","state":"text"}""", "kind")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"\ud800"}""", "state")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"text","model":""}""", "model")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"text","options":[{"name":"a"}]}""", "noul")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":"text"}""", "2 to 255")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":"text","options":[{"name":"a"}]}""", "2 to 255")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":"text","options":[{"name":"a"},null]}""", "name")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":"text","options":[{"name":"a"},{"name":""}]}""", "name")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":"text","options":[{"name":"a"},{"name":" b"}]}""", "name")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":"text","options":[{"name":"a"},{"name":"b\nc"}]}""", "name")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":"text","options":[{"name":"a"},{"name":"a"}]}""", "twice")]
    [InlineData("""{"kind":"sample","question":"Sample?","state":"text"}""", "kind")]
    [InlineData("""{"kind":"noul","question":"Sample?"}""", "state")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"text","questoin":"typing mistake"}""", "questoin")]
    [InlineData("null", "object")]
    [InlineData("not json", "invalid")]
    public void Names_the_problem_of_an_invalid_request(string json, string mentioned)
    {
        var failure = Assert.Throws<ClientException>(
            () => DecisionRequestValidator.Validate(RequestInput.ParseRequest(json)));

        Assert.Equal(ExitCodes.InvalidUsage, failure.ExitCode);
        Assert.Contains(mentioned, failure.Message);
    }

    [Fact]
    public void A_scale_has_at_most_ten_levels()
    {
        DecisionRequestValidator.Validate(Scale(10));

        Assert.Throws<ClientException>(() => DecisionRequestValidator.Validate(Scale(11)));
    }

    private static DecisionRequest Scale(int levels) => Requests.Score(
        "Sample?", "sample", [.. Enumerable.Range(0, levels).Select(level => new DecisionOption($"level {level}"))]);
}
