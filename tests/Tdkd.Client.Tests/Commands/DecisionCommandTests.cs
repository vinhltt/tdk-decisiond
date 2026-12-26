using System.Text.Json.Nodes;
using Tdkd.Client.Tests.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Commands;

public sealed class DecisionCommandTests : IDisposable
{
    private const string Request =
        """{"kind":"choice","question":"Which?","state":{"plan":"sample"},"options":[{"name":"a","description":"When a"},{"name":"b"}]}""";

    private const string ChoiceAnswer =
        """{"model":"sample-model-1","answers":{"answer":{"type":"choice","choice":"b","probabilities":{"b":0.7,"a":0.3}}}}""";

    private readonly ClientHarness _client = new();

    public DecisionCommandTests() => _client.Variables["TDKD_PROFILE"] = "sample-dev";

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task Decide_reads_standard_input_and_prints_one_line_of_JSON()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(200, ChoiceAnswer);

        var result = _client.RunWithInput(Request, "decide");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal(
            """{"kind":"choice","schema_version":1,"answer":"b","p":0.7,"probabilities":{"a":0.3,"b":0.7},"model":"sample-model-1","provider":"openrouter","profile":"sample-dev"}""",
            result.Output.TrimEnd());
    }

    [Fact]
    public async Task Decide_reads_a_file()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => new FakeResponse(200, ChoiceAnswer);
        ClientHarness.WriteFile(_client.PathOf("request.json"), Request);

        var result = _client.Run("decide", "--request-file", _client.PathOf("request.json"));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal("""{"plan":"sample"}""", BodyOf(Assert.Single(broker.Forwarded))["state"]!.ToJsonString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("""{"kind":"choice","question":"Which?","state":"text","options":[{"name":"a"}]}""")]
    [InlineData("""{"kind":7,"question":"Which?","state":"text","options":[{"name":"a"},{"name":"b"}]}""")]
    [InlineData("""{"kind":1,"question":"Which?","state":"text","options":[{"name":"a"},{"name":"b"}]}""")]
    [InlineData("""{"kind":"1","question":"Which?","state":"text","options":[{"name":"a"},{"name":"b"}]}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":{}}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":[]}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":{"a":"\ud800"}}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":{"a":[{"\udc00":1}]}}""")]
    [InlineData("""{"kind":"noul","question":"\ud800","state":"text"}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"text","model":"\ud800"}""")]
    [InlineData("""{"kind":"choice","question":"Which?","state":"text","options":[{"name":"\ud800"},{"name":"b"}]}""")]
    [InlineData("""{"kind":"choice","question":"Which?","state":"text","options":[{"name":"a","description":"\ud800"},{"name":"b"}]}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":"first","state":"second"}""")]
    [InlineData("""{"kind":"noul","question":"Sample?","state":{"a":"first","a":"second"}}""")]
    public async Task An_invalid_request_is_refused_before_the_broker_is_asked(string request)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var result = _client.RunWithInput(request, "decide");

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Empty(broker.Requests);
    }

    [Fact]
    public async Task Is_sends_the_content_of_the_state_file_as_text()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        ClientHarness.WriteFile(_client.PathOf("state.md"), "# Đây là {nội dung}\n");

        var result = _client.Run(
            "is", "--question", "Sample?", "--state-file", _client.PathOf("state.md"), "--model", "sample-model-2");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.StartsWith("""{"kind":"noul","schema_version":1,"answer":true,"p":0.9,""", result.Output);
        var body = BodyOf(Assert.Single(broker.Forwarded));
        Assert.Equal("# Đây là {nội dung}\n", (string?)body["state"]);
        Assert.Equal("sample-model-2", (string?)body["model"]);
    }

    [Fact]
    public async Task A_no_is_a_successful_answer()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => FakeBroker.Noul(0.1);

        var result = _client.Run("is", "--question", "Sample?");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("\"answer\":false", result.Output);
    }

    [Fact]
    public async Task Choose_and_score_pass_their_options_in_order()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = request => new FakeResponse(200, request.BodyText.Contains("\"choice\"")
            ? ChoiceAnswer
            : """{"answers":{"answer":{"type":"score","score":1.5}}}""");

        var choice = _client.Run("choose", "--question", "Which?", "--option", "b", "--option", "a");
        var score = _client.Run("score", "--question", "How?", "--option", "low", "--option", "mid", "--option", "high");

        Assert.Contains("\"answer\":\"b\"", choice.Output);
        Assert.Contains("\"answer\":1.5", score.Output);
        Assert.Equal("""{"b":null,"a":null}""", CriteriaOf(broker.Forwarded[0]));
        Assert.Equal("""["low","mid","high"]""", CriteriaOf(broker.Forwarded[1]));
    }

    [Fact]
    public async Task A_missing_state_file_is_a_usage_error()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var result = _client.Run("is", "--question", "Sample?", "--state-file", _client.PathOf("missing"));

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Empty(broker.Requests);
    }

    [Fact]
    public async Task The_provider_option_picks_the_binding_and_its_adapter()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev",
            FakeBroker.Binding(ProviderNames.OpenRouter),
            FakeBroker.Binding("sample-endpoint", WireFormat.OpenAiDecisions)));
        broker.Forward = _ => new FakeResponse(
            200, """{"answers":[{"type":"predicate","name":"answer","probability":0.8}]}""");

        var result = _client.Run("is", "--question", "Sample?", "--provider", "sample-endpoint", "--model", "sample-model-2");

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Contains("\"model\":\"sample-model-2\",\"provider\":\"sample-endpoint\"", result.Output);
        var request = Assert.Single(broker.Forwarded);
        Assert.Equal("sample-endpoint", request.Headers[BrokerProtocol.BindingHeader]);
        Assert.Equal("/v1/decisions", request.Headers[BrokerProtocol.UpstreamPathHeader]);
    }

    [Theory]
    [InlineData("gemini")]
    [InlineData("https://upstream.example")]
    [InlineData("")]
    public async Task A_provider_that_the_profile_does_not_have_is_not_allowed(string provider)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var result = _client.Run("is", "--question", "Sample?", "--provider", provider);

        Assert.Equal(ExitCodes.NotAllowed, result.ExitCode);
        Assert.Contains("It has: openrouter", result.Error);
        Assert.Empty(broker.Forwarded);
    }

    [Fact]
    public async Task Without_a_default_provider_the_only_binding_is_used_and_several_are_not_guessed()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        var one = FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter)) with { DefaultBinding = null };
        var two = one with { Bindings = [.. one.Bindings, FakeBroker.Binding(ProviderNames.TypeSafe)] };

        broker.Status = FakeBroker.StatusWith(one);
        Assert.Equal(ExitCodes.Success, _client.Run("is", "--question", "Sample?").ExitCode);

        broker.Status = FakeBroker.StatusWith(two);
        Assert.Equal(ExitCodes.NotAllowed, _client.Run("is", "--question", "Sample?").ExitCode);
    }

    [Fact]
    public async Task The_only_allowed_model_replaces_the_default()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter) with { AllowedModels = ["sample-model-3"] }));

        Assert.Equal(ExitCodes.Success, _client.Run("is", "--question", "Sample?").ExitCode);

        Assert.Equal("sample-model-3", (string?)BodyOf(Assert.Single(broker.Forwarded))["model"]);
    }

    [Fact]
    public async Task A_project_profile_that_is_not_unlocked_does_not_fall_back_to_the_default()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        _client.Variables.Clear();
        _client.WriteConfig("""{"default_profile":"sample-dev"}""");
        _client.WriteProjectFile("""{"profile":"sample-other"}""");

        var result = _client.Run("is", "--question", "Sample?");

        Assert.Equal(ExitCodes.ProfileNotUnlocked, result.ExitCode);
        Assert.Contains("Ask the user to run 'tdkd-broker unlock --profile sample-other' in their own terminal", result.Error);
        Assert.Empty(broker.Forwarded);
    }

    [Fact]
    public async Task A_profile_that_the_service_does_not_have_is_added_by_an_administrator()
    {
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        _client.UseService();

        var result = _client.Run("is", "--question", "Sample?", "--profile", "sample-other");

        Assert.Equal((ExitCodes.ProfileNotUnlocked, ""), (result.ExitCode, result.Output));
        Assert.Contains("the profile sample-other (from --profile) is not in the vault of the broker service", result.Error);
        Assert.Contains(
            $"'{ServicePaths.AdministratorCommandFor(_client.User.Os, "provision --profile sample-other --provider <provider>")}' in "
            + Guidance.AdministratorTerminal(_client.User.Os),
            result.Error);
        Assert.DoesNotContain("unlock", result.Error);
        Assert.Empty(service.Forwarded);
    }

    /// <summary>The service is installed, but the answer came from a broker of the user, and that one can be unlocked.</summary>
    [Fact]
    public async Task A_profile_that_a_broker_of_the_user_does_not_have_is_unlocked_on_a_machine_with_the_service_too()
    {
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        user.Status = user.Status with { Protection = ProtectionLevel.L2 };
        _client.UseService();

        var result = _client.Run("is", "--question", "Sample?", "--profile", "sample-other");

        Assert.Equal(ExitCodes.ProfileNotUnlocked, result.ExitCode);
        Assert.Contains("is not unlocked. Ask the user to run 'tdkd-broker unlock --profile sample-other'", result.Error);
        Assert.DoesNotContain("provision", result.Error);
    }

    [Fact]
    public async Task A_profile_without_a_provider_gets_its_key_where_the_broker_keeps_it()
    {
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        user.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev"));
        var ofUser = _client.Run("is", "--question", "Sample?");
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        service.Status = user.Status;
        _client.UseService();
        var ofService = _client.Run("is", "--question", "Sample?");

        Assert.Equal((ExitCodes.NotAllowed, ExitCodes.NotAllowed), (ofUser.ExitCode, ofService.ExitCode));
        Assert.Contains("add a key with 'tdkd-broker key add' and to unlock again", ofUser.Error);
        Assert.Contains("provision --profile sample-dev --provider <provider>'", ofService.Error);
        Assert.DoesNotContain("unlock", ofService.Error);
    }

    [Fact]
    public async Task Without_a_selected_profile_the_unlocked_ones_are_named_but_not_used()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        _client.Variables.Clear();

        var result = _client.Run("is", "--question", "Sample?");

        Assert.Equal(ExitCodes.ProfileInvalid, result.ExitCode);
        Assert.Contains("Unlocked profiles: sample-dev", result.Error);
        Assert.Empty(broker.Forwarded);
    }

    [Fact]
    public async Task Models_lists_the_default_and_the_allowed_models_of_each_binding()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev",
            FakeBroker.Binding(ProviderNames.OpenRouter),
            FakeBroker.Binding(ProviderNames.TypeSafe) with { AllowedModels = ["jev-1.16.0", "jev-1.14.0"] },
            FakeBroker.Binding(ProviderNames.Gemini) with { AllowedModels = [] }));

        var all = _client.Run("models");
        var one = _client.Run("models", "--provider", "typesafe");

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (all.ExitCode, one.ExitCode));
        Assert.Equal(
            """{"schema_version":1,"profile":"sample-dev","providers":[{"provider":"openrouter","default_model":"typesafe/jev-1.16"},{"provider":"typesafe","default_model":"jev-1.16.0","allowed_models":["jev-1.16.0","jev-1.14.0"]},{"provider":"gemini","allowed_models":[]}]}""",
            all.Output.TrimEnd());
        Assert.Equal(
            """{"schema_version":1,"profile":"sample-dev","providers":[{"provider":"typesafe","default_model":"jev-1.16.0","allowed_models":["jev-1.16.0","jev-1.14.0"]}]}""",
            one.Output.TrimEnd());
        Assert.Empty(broker.Forwarded);
    }

    [Fact]
    public async Task Models_shows_the_list_of_the_profile_and_what_is_wrong_with_it()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter) with { AllowedModels = ["sample-model-1", "sample-model-2"] }));
        _client.WriteConfig("""{"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample-model-1"},{"provider":"openrouter"},{"provider":"typesafe"},{"provider":"typesafe","model":"sample-model-3"}]}]}""");

        var all = _client.Run("models");
        var one = _client.Run("models", "--provider", "openrouter");

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (all.ExitCode, one.ExitCode));
        Assert.EndsWith(
            ""","model_order":[{"provider":"openrouter","model":"sample-model-1"},{"provider":"openrouter","model":"typesafe/jev-1.16","problem":"model_not_allowed"},{"provider":"typesafe","problem":"provider_not_available"},{"provider":"typesafe","model":"sample-model-3","problem":"provider_not_available"}]}""",
            all.Output.TrimEnd());
        Assert.DoesNotContain("model_order", one.Output);
        Assert.Empty(broker.Forwarded);
    }

    private static JsonNode BodyOf(RecordedRequest request) => JsonNode.Parse(request.Body)!;

    private static string CriteriaOf(RecordedRequest request) =>
        BodyOf(request)["questions"]!["answer"]!["criteria"]!.ToJsonString();
}
