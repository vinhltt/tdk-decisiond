using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Tests.Decisions;

public class DecisionJsonTests
{
    [Fact]
    public void Reads_a_choice_request()
    {
        var request = Read(
            """
            {
              "kind": "choice",
              "question": "Which step comes first?",
              "state": { "plan": "sample" },
              "options": [{ "name": "test", "description": "Run the tests" }, { "name": "release" }],
              "model": "sample-model-1"
            }
            """);

        Assert.Equal(DecisionKind.Choice, request.Kind);
        Assert.Equal("Which step comes first?", request.Question);
        Assert.Equal("sample", request.State.GetProperty("plan").GetString());
        Assert.Equal([new DecisionOption("test", "Run the tests"), new DecisionOption("release")], request.Options);
        Assert.Equal("sample-model-1", request.Model);
    }

    [Theory]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"text"}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":["a","b"]}""")]
    public void State_may_be_text_or_structured(string json)
    {
        Assert.Null(Read(json).Options);
    }

    [Theory]
    [InlineData("""{"question":"Sample?","state":"text"}""")]
    [InlineData("""{"kind":"noul","state":"text"}""")]
    [InlineData("""{"kind":"noul","question":"Sample?"}""")]
    [InlineData("""{"kind":"sample","question":"Sample?","state":"text"}""")]
    [InlineData("""{"kind":"choice","question":"Sample?","state":"text","options":[{"description":"no name"}]}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"text","questoin":"typing mistake"}""")]
    public void Incomplete_or_unknown_fields_are_rejected(string json)
    {
        Assert.Throws<JsonException>(() => Read(json));
    }

    [Fact]
    public void Noul_answer_has_the_documented_shape()
    {
        AssertJson(
            """{"kind":"noul","schema_version":1,"answer":true,"p":0.81,"model":"sample-model-1","provider":"openrouter","profile":"sample-dev","usage":{"input_tokens":120,"output_tokens":1}}""",
            new NoulAnswer
            {
                Answer = true,
                P = 0.81,
                Model = "sample-model-1",
                Provider = "openrouter",
                Profile = "sample-dev",
                Usage = new TokenUsage { InputTokens = 120, OutputTokens = 1 },
            });
    }

    [Fact]
    public void Choice_answer_has_the_documented_shape()
    {
        AssertJson(
            """{"kind":"choice","schema_version":1,"answer":"test","p":0.7,"probabilities":{"test":0.7,"release":0.3},"model":"sample-model-1","provider":"openrouter","profile":"sample-dev"}""",
            new ChoiceAnswer
            {
                Answer = "test",
                P = 0.7,
                Probabilities = new Dictionary<string, double> { ["test"] = 0.7, ["release"] = 0.3 },
                Model = "sample-model-1",
                Provider = "openrouter",
                Profile = "sample-dev",
            });
    }

    [Fact]
    public void Score_answer_has_the_documented_shape()
    {
        AssertJson(
            """{"kind":"score","schema_version":1,"answer":1.5,"model":"sample-model-1","provider":"sample-endpoint","profile":"sample-dev"}""",
            new ScoreAnswer
            {
                Answer = 1.5,
                Model = "sample-model-1",
                Provider = "sample-endpoint",
                Profile = "sample-dev",
            });
    }

    private static void AssertJson(string json, DecisionAnswer answer) =>
        Assert.Equal(json, JsonSerializer.Serialize(answer, DecisionJsonContext.Default.DecisionAnswer));

    private static DecisionRequest Read(string json) =>
        JsonSerializer.Deserialize(json, DecisionJsonContext.Default.DecisionRequest)!;
}
