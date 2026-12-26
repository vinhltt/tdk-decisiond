using System.Text.Json;
using System.Text.Json.Nodes;
using Tdkd.Client.Tests.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Client.Tests.Batch;

/// <summary><c>tdkd decide-batch</c> against a fake broker. The pauses end at once and move the clock.</summary>
public sealed class BatchCommandTests : IDisposable
{
    private const string OneAtATime = """{"rate_limits":{"max_parallel":1}}""";
    private const string Model = "sample-model-1";

    private readonly ClientHarness _client = new();

    public BatchCommandTests() => _client.Variables["TDKD_PROFILE"] = "sample-dev";

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task Every_question_gets_one_line_with_the_answer_that_decide_prints()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = request => FakeBroker.Noul(QuestionIn(request) == "q3" ? 0.1 : 0.9);

        var batch = Ask(Questions(5));
        var single = _client.RunWithInput("""{"kind":"noul","question":"q3","state":"sample"}""", "decide");

        Assert.Equal(ExitCodes.Success, batch.ExitCode);
        Assert.Equal(["q1", "q2", "q3", "q4", "q5"], batch.Lines.Select(line => (string)line["id"]!).Order());
        Assert.All(batch.Lines, line => Assert.Equal(["id", "answer"], line.Select(field => field.Key)));
        Assert.Contains($$"""{"id":"q3","answer":{{single.Output.TrimEnd()}}}""", batch.Output);
        Assert.Equal("tdkd: 5 of 5 questions were answered\n", batch.Error);
        Assert.Empty(_client.Pauses);
    }

    [Fact]
    public async Task The_questions_can_come_from_a_file_with_empty_lines_and_line_ends_of_Windows()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        var file = _client.PathOf("batch.jsonl");
        ClientHarness.WriteFile(file, $"\uFEFF{Question("a")}\r\n\r\n   \r\n{Question("b")}");

        var result = _client.Run("decide-batch", "--request-file", file);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(2, broker.Forwarded.Count);
    }

    /// <summary>The provider may have charged them, so none of them is asked again.</summary>
    [Fact]
    public async Task A_failure_of_one_question_leaves_the_others_alone()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = request => QuestionIn(request) switch
        {
            "q1" => new FakeResponse(500, "{}"),
            "q2" => new FakeResponse(408, "{}"),
            "q3" => new FakeResponse(409, "{}"),
            "q4" => new FakeResponse(400, """{"error":{"message":"sample reason"}}"""),
            "q5" => new FakeResponse(200, """{"model":"sample-model-1","answers":{"answer":{"type":"refusal"}}}"""),
            "q6" => new FakeResponse(200, "{}"),
            "q7" => FakeBroker.Error(BrokerErrorCodes.UpstreamTimeout),
            "q8" => FakeBroker.Error(BrokerErrorCodes.UpstreamUnreachable),
            "q9" => FakeBroker.Error(BrokerErrorCodes.UpstreamResponseTooLarge),
            _ => FakeBroker.Noul(0.9),
        };

        var batch = Ask(Questions(10));

        Assert.Equal(ExitCodes.BatchIncomplete, batch.ExitCode);
        Assert.Equal(10, broker.Forwarded.Count);
        Assert.Equal(
            [
                "q1 40 upstream_failed", "q10", "q2 40 upstream_failed", "q3 40 upstream_failed", "q4 42 request_rejected",
                "q5 43 refused", "q6 40 unusable_answer", "q7 40 timeout", "q8 40 unreachable", "q9 40 unusable_answer",
            ],
            batch.Outcomes.Order(StringComparer.Ordinal));
        Assert.Contains("sample reason", (string)batch.ErrorOf("q4")["message"]!);
        Assert.Equal(
            "tdkd: 1 of 10 questions were answered. Without an answer: 3 upstream_failed, 2 unusable_answer, 1 refused, "
            + "1 request_rejected, 1 timeout, 1 unreachable\n",
            batch.Error);
        Assert.Empty(_client.Pauses);
    }

    [Fact]
    public async Task Without_any_answer_the_first_question_in_the_input_gives_the_exit_code()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = request => new FakeResponse(QuestionIn(request) == "q1" ? 422 : 500, "{}");

        Assert.Equal(ExitCodes.UpstreamRequestRejected, Ask(Questions(3)).ExitCode);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(529)]
    public async Task A_question_that_meets_a_rate_limit_is_asked_again_after_pauses_that_grow(int status)
    {
        _client.WriteConfig(OneAtATime);
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => broker.Forwarded.Count <= 5 ? new FakeResponse(status, "{}") : FakeBroker.Noul(0.9);

        var batch = Ask(Questions(3));

        Assert.Equal(ExitCodes.Success, batch.ExitCode);
        AssertPauses(5, 15, 30, 60, 60);
        Assert.Equal(["q1", "q1", "q1", "q1", "q1", "q1", "q2", "q3"], broker.Forwarded.Select(QuestionIn));
        Assert.Single(broker.Forwarded.Select(ModelIn).Distinct());
    }

    [Fact]
    public async Task The_pause_that_the_provider_asks_for_is_kept_also_when_it_is_long()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => broker.Forwarded.Count == 1 ? Busy(120) : FakeBroker.Noul(0.9);

        Assert.Equal(ExitCodes.Success, Ask(Questions(1)).ExitCode);

        AssertPauses(120);
    }

    /// <summary>A real limit lasts longer than the second that some providers name every time.</summary>
    [Fact]
    public async Task A_provider_that_asks_for_one_second_again_and_again_does_not_use_up_the_pauses()
    {
        _client.WriteConfig("""{"rate_limits":{"max_parallel":4}}""");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ =>
            TimeSpan.FromTicks(_client.Clock.GetTimestamp()) < TimeSpan.FromSeconds(25) ? Busy(1) : FakeBroker.Noul(0.9);

        var batch = Ask(Questions(8));

        Assert.Equal((ExitCodes.Success, 8), (batch.ExitCode, batch.Lines.Count));
        AssertPauses(5, 15, 30);
    }

    [Fact]
    public async Task Questions_that_are_limited_together_make_one_pause()
    {
        _client.WriteConfig("""{"rate_limits":{"max_parallel":4}}""");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        using var together = new Barrier(4);
        var count = 0;
        broker.Forward = _ =>
        {
            if (Interlocked.Increment(ref count) > 4)
            {
                return FakeBroker.Noul(0.9);
            }

            Assert.True(together.SignalAndWait(TimeSpan.FromSeconds(30)), "The four questions did not run at the same time");
            return Busy(20);
        };

        Assert.Equal(ExitCodes.Success, Ask(Questions(6)).ExitCode);

        AssertPauses(20);
        Assert.Equal(10, broker.Forwarded.Count);
    }

    [Fact]
    public async Task A_pause_that_does_not_fit_in_the_time_ends_the_batch()
    {
        _client.WriteConfig(OneAtATime);
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = request => QuestionIn(request) == "q1" ? FakeBroker.Noul(0.9) : Busy(3600);

        var batch = Ask(Questions(4));

        Assert.Equal(ExitCodes.BatchIncomplete, batch.ExitCode);
        Assert.Equal(["q1", "q2 40 rate_limited", "q3 40 rate_limited", "q4 40 rate_limited"], batch.Outcomes.Order());
        Assert.Contains("asks for a pause of 3600 seconds", (string)batch.ErrorOf("q4")["message"]!);
        Assert.Contains("tdkd: the batch stopped waiting for the rate limit: openrouter answered with HTTP 429", batch.Error);
        Assert.EndsWith("tdkd: 1 of 4 questions were answered. Without an answer: 3 rate_limited\n", batch.Error);
        Assert.Equal(2, broker.Forwarded.Count);
        Assert.Empty(_client.Pauses);
    }

    [Fact]
    public async Task The_batch_gives_up_after_six_pauses_without_an_answer()
    {
        _client.WriteConfig(OneAtATime);
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => Busy(1);

        var batch = Ask(Questions(3));

        Assert.Equal(ExitCodes.UpstreamFailed, batch.ExitCode);
        Assert.All(batch.Outcomes, outcome => Assert.EndsWith(" 40 rate_limited", outcome));
        AssertPauses(5, 15, 30, 60, 60, 60);
        Assert.Equal(7, broker.Forwarded.Count);
    }

    [Fact]
    public async Task An_answer_between_two_pauses_starts_the_count_again()
    {
        _client.WriteConfig(OneAtATime);
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => broker.Forwarded.Count % 4 == 0 ? FakeBroker.Noul(0.9) : Busy(1);

        Assert.Equal(ExitCodes.Success, Ask(Questions(3)).ExitCode);

        AssertPauses(5, 15, 30, 5, 15, 30, 5, 15, 30);
    }

    [Fact]
    public async Task No_question_is_sent_later_than_480_seconds_after_the_start()
    {
        _client.WriteConfig(OneAtATime);
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ =>
        {
            _client.Clock.Advance(TimeSpan.FromSeconds(broker.Forwarded.Count < 9 ? 60 : 1));
            return FakeBroker.Noul(0.9);
        };

        var batch = Ask(Questions(11));

        Assert.Equal(ExitCodes.BatchIncomplete, batch.ExitCode);
        Assert.Equal(9, broker.Forwarded.Count);
        Assert.Equal(["q10 40 out_of_time", "q11 40 out_of_time"], batch.Outcomes.Where(outcome => outcome.Contains(' ')).Order());
        Assert.Contains("tdkd: the batch sends no question later than 480 seconds after its start\n", batch.Error);
    }

    [Fact]
    public async Task The_time_to_read_the_input_counts_as_well()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        _client.OnStandardInput = () => _client.Clock.Advance(TimeSpan.FromSeconds(481));

        var batch = Ask(Questions(2));

        Assert.Equal(ExitCodes.UpstreamFailed, batch.ExitCode);
        Assert.Equal(["q1 40 out_of_time", "q2 40 out_of_time"], batch.Outcomes.Order());
        Assert.Empty(broker.Forwarded);
    }

    /// <summary>The user has unlocked again shortly before the end, so nobody has to unlock anything.</summary>
    [Fact]
    public async Task A_question_that_lost_its_broker_and_cannot_wait_for_its_turn_is_out_of_time()
    {
        _client.WriteConfig("""{"rate_limits":{"max_parallel":1,"requests_per_minute":1}}""");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = request =>
        {
            if (QuestionIn(request) != "q1")
            {
                return null;
            }

            _client.Clock.Advance(TimeSpan.FromSeconds(440));
            return FakeBroker.Noul(0.9);
        };

        var batch = Ask(Questions(3));

        Assert.Equal(ExitCodes.BatchIncomplete, batch.ExitCode);
        Assert.Equal(["q1", "q2 40 out_of_time", "q3 40 out_of_time"], batch.Outcomes.Order());
        Assert.Contains("The question may still cost money", (string)batch.ErrorOf("q2")["message"]!);
        Assert.DoesNotContain("unlock", batch.Error + batch.Output);
        Assert.Equal(2, broker.Forwarded.Count);
    }

    [Theory]
    [InlineData(479.95, false)] // The time is up while the client looks for the next broker.
    [InlineData(479.95, true)] // The same, and no other broker comes.
    [InlineData(485, false)]
    public async Task A_question_that_loses_its_broker_when_the_time_is_up_is_out_of_time(double seconds, bool isLastBroker)
    {
        _client.WriteConfig("""{"rate_limits":{"max_parallel":1,"requests_per_minute":1}}""");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ =>
        {
            _client.Clock.Advance(TimeSpan.FromSeconds(seconds));
            broker.IsStopping = isLastBroker;
            return null;
        };

        var batch = Ask(Questions(2));

        Assert.Equal(ExitCodes.UpstreamFailed, batch.ExitCode);
        Assert.Equal(["q1 40 out_of_time", "q2 40 out_of_time"], batch.Outcomes.Order());
        Assert.Single(broker.Forwarded);
    }

    [Fact]
    public async Task A_question_that_is_still_running_after_540_seconds_is_given_up_on()
    {
        _client.WriteConfig(OneAtATime);
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        using var isGivenUpOn = new ManualResetEventSlim();
        broker.Forward = request =>
        {
            if (QuestionIn(request) == "q1")
            {
                return FakeBroker.Noul(0.9);
            }

            _client.Clock.Advance(TimeSpan.FromSeconds(540));
            isGivenUpOn.Wait(TimeSpan.FromSeconds(30));
            return FakeBroker.Noul(0.9);
        };

        var batch = Ask(Questions(3));
        isGivenUpOn.Set();

        Assert.Equal(["q1", "q2 40 out_of_time", "q3 40 out_of_time"], batch.Outcomes.Order());
        Assert.Contains("540 seconds after its start. The question may still cost money", (string)batch.ErrorOf("q2")["message"]!);
    }

    [Theory]
    [InlineData(401, null, ExitCodes.UpstreamAuthRejected, "unauthorized")]
    [InlineData(402, null, ExitCodes.UpstreamAuthRejected, "account_limit")]
    [InlineData(403, null, ExitCodes.UpstreamAuthRejected, "forbidden")]
    [InlineData(0, BrokerErrorCodes.BudgetExhausted, ExitCodes.BudgetExhausted, "budget")]
    [InlineData(0, BrokerErrorCodes.ProfileNotUnlocked, ExitCodes.ProfileNotUnlocked, "profile_not_unlocked")]
    [InlineData(0, BrokerErrorCodes.ModelNotAllowed, ExitCodes.NotAllowed, "model_not_allowed")]
    [InlineData(0, BrokerErrorCodes.UpstreamTlsFailed, ExitCodes.UpstreamFailed, "upstream_tls_failed")]
    [InlineData(0, BrokerErrorCodes.UpstreamResponseWithheld, ExitCodes.UpstreamFailed, "upstream_response_withheld")]
    [InlineData(0, BrokerErrorCodes.ProtocolMismatch, ExitCodes.ProtocolMismatch, "protocol_mismatch")]
    [InlineData(0, BrokerErrorCodes.InternalError, ExitCodes.InternalError, "internal_error")]
    [InlineData(0, "sample_code_of_a_newer_broker", ExitCodes.InternalError, "internal_error")]
    [InlineData(0, null, ExitCodes.BrokerLocked, "broker_locked")]
    public async Task A_failure_that_every_question_would_meet_stops_the_batch(int status, string? code, int exitCode, string reason)
    {
        _client.WriteConfig(OneAtATime);
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = request =>
        {
            if (QuestionIn(request) == "q1")
            {
                return FakeBroker.Noul(0.9);
            }

            // Without a status and a code, the broker is locked in the middle of the question.
            broker.IsStopping = status == 0 && code is null;
            return code is not null ? FakeBroker.Error(code) : status == 0 ? null : new FakeResponse(status, "{}");
        };

        var batch = Ask(Questions(4));

        Assert.Equal(ExitCodes.BatchIncomplete, batch.ExitCode);
        Assert.Equal(
            ["q1", $"q2 {exitCode} {reason}", $"q3 {exitCode} not_sent", $"q4 {exitCode} not_sent"], batch.Outcomes.Order());
        Assert.Equal(["q1", "q2"], broker.Forwarded.Select(QuestionIn).Distinct());
        var message = (string)batch.ErrorOf("q2")["message"]!;
        Assert.Equal(
            $"tdkd: {message}\ntdkd: 1 of 4 questions were answered. Without an answer: 2 not_sent, 1 {reason}\n", batch.Error);
        Assert.Contains("the batch stopped at the question q2", (string)batch.ErrorOf("q4")["message"]!);
    }

    [Fact]
    public void A_locked_broker_leaves_every_question_without_an_answer()
    {
        var batch = Ask(Questions(3));

        Assert.Equal(ExitCodes.BrokerLocked, batch.ExitCode);
        Assert.Equal(["q1 20 broker_locked", "q2 20 not_sent", "q3 20 not_sent"], batch.Outcomes);
        Assert.Contains("Ask the user to run 'tdkd-broker unlock'", batch.Error);
    }

    [Fact]
    public async Task Settings_that_do_not_fit_are_reported_like_by_the_other_commands()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        var ofProfile = Ask(Questions(1), "--profile", "sample-other");
        var ofProvider = Ask(Questions(1), "--provider", "sample-gone");
        _client.WriteConfig("""{"rate_limits":{"max_parallel":0}}""");
        var ofConfig = Ask(Questions(1));

        Assert.Equal(["q1 21 profile_not_unlocked"], ofProfile.Outcomes);
        Assert.Equal(["q1 31 provider_not_available"], ofProvider.Outcomes);
        Assert.Equal(["q1 22 profile_invalid"], ofConfig.Outcomes);
        Assert.Equal((21, 31, 22), (ofProfile.ExitCode, ofProvider.ExitCode, ofConfig.ExitCode));
        Assert.Empty(broker.Forwarded);
    }

    [Theory]
    [InlineData("line 2: ", "id", """{"kind":"noul","question":"Sample?","state":"sample"}""")]
    [InlineData("line 2: ", "an id has 1 to 64", """{"id":"","kind":"noul","question":"Sample?","state":"sample"}""")]
    [InlineData("line 2: ", "an id has 1 to 64", """{"id":"a b","kind":"noul","question":"Sample?","state":"sample"}""")]
    [InlineData("line 2: ", "an id has 1 to 64", """{"id":"ä","kind":"noul","question":"Sample?","state":"sample"}""")]
    [InlineData("line 2: ", "", """{"id":null,"kind":"noul","question":"Sample?","state":"sample"}""")]
    [InlineData("line 2: ", "", """{"id":7,"kind":"noul","question":"Sample?","state":"sample"}""")]
    [InlineData("line 2: ", "the id first is already used in line 1", """{"id":"first","kind":"noul","question":"Sample?","state":"sample"}""")]
    [InlineData("line 2: ", "sample_field", """{"id":"a","kind":"noul","question":"Sample?","state":"sample","sample_field":1}""")]
    [InlineData("line 2: ", "the question is empty", """{"id":"a","kind":"noul","question":" ","state":"sample"}""")]
    [InlineData("line 2: ", "a choice needs 2 to 255 options", """{"id":"a","kind":"choice","question":"Sample?","state":"sample"}""")]
    [InlineData("line 2: ", "names the model sample-model-2, but the one in line 1 names no model", """{"id":"a","kind":"noul","question":"Sample?","state":"sample","model":"sample-model-2"}""")]
    [InlineData("line 2: ", "", "[]")]
    [InlineData("line 2: ", "must be a JSON object", "null")]
    [InlineData("line 2: ", "", "sample")]
    [InlineData("line 2: ", "", "{")]
    public async Task One_wrong_line_is_named_and_keeps_every_question_from_being_sent(string line, string problem, string json)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var result = _client.RunWithInput($"{Question("first")}\n{json}\n{Question("last")}\n", "decide-batch");

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.StartsWith($"tdkd: {line}", result.Error);
        Assert.Contains(problem, result.Error);
        Assert.Empty(broker.Requests);
    }

    [Fact]
    public async Task A_batch_has_1_to_500_questions()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var none = _client.RunWithInput("\n \n", "decide-batch");
        var tooMany = _client.RunWithInput(string.Join('\n', Questions(501)), "decide-batch");
        Assert.Empty(broker.Requests);
        var most = Ask(Questions(500));

        Assert.Equal((ExitCodes.InvalidUsage, ExitCodes.InvalidUsage), (none.ExitCode, tooMany.ExitCode));
        Assert.Contains("the batch has no question", none.Error);
        Assert.Contains("line 501: a batch has at most 500 questions", tooMany.Error);
        Assert.Equal((ExitCodes.Success, 500), (most.ExitCode, most.Lines.Count));
    }

    [Fact]
    public async Task A_state_that_is_too_long_for_the_model_is_found_before_anything_is_sent()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(ProviderNames.Cloudflare)));

        var result = _client.RunWithInput($"{Question("a")}\n{Question("b", state: new string('x', 70_000))}", "decide-batch");

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.StartsWith("tdkd: line 2: the state is 70000 bytes long", result.Error);
        Assert.Contains("Shorten the state", result.Error);
        Assert.Empty(broker.Forwarded);
    }

    /// <summary>Another model would give probabilities that cannot be compared with those of the rest of the batch.</summary>
    [Fact]
    public async Task Only_the_first_model_of_a_list_is_asked_whatever_happens()
    {
        _client.WriteConfig(
            """{"rate_limits":{"max_parallel":1},"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample-model-1"},{"provider":"typesafe"}]}]}""");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev", FakeBroker.Binding(ProviderNames.TypeSafe), FakeBroker.Binding(ProviderNames.OpenRouter)));
        broker.Forward = request => QuestionIn(request) == "q1" ? new FakeResponse(500, "{}") : new FakeResponse(403, "{}");

        var batch = Ask(Questions(3));

        Assert.Equal(["q1 40 upstream_failed", "q2 41 forbidden", "q3 41 not_sent"], batch.Outcomes);
        Assert.All(broker.Forwarded, request => Assert.Equal(
            (Model, "openrouter"), (ModelIn(request), request.Headers[BrokerProtocol.BindingHeader])));
    }

    [Fact]
    public async Task A_first_model_of_a_list_that_is_not_allowed_is_not_replaced_by_the_next_one()
    {
        _client.WriteConfig(
            """{"model_order":[{"profile":"sample-dev","models":[{"provider":"openrouter","model":"sample/model-2"},{"provider":"openrouter","model":"sample/model-1"}]}]}""");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(FakeBroker.ProfileWith(
            "sample-dev", FakeBroker.Binding(ProviderNames.OpenRouter) with { AllowedModels = ["sample/model-1"] }));

        var batch = Ask(Questions(2));

        Assert.Equal((ExitCodes.NotAllowed, "q1 31 model_not_allowed"), (batch.ExitCode, batch.Outcomes[0]));
        Assert.Empty(broker.Forwarded);
    }

    [Fact]
    public async Task A_model_that_every_request_names_is_asked()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var batch = Ask([Question("a", model: "sample-model-7"), Question("b", model: "sample-model-7")]);

        Assert.Equal(ExitCodes.Success, batch.ExitCode);
        Assert.All(broker.Forwarded, request => Assert.Equal("sample-model-7", ModelIn(request)));
    }

    [Fact]
    public async Task No_more_requests_start_in_a_minute_than_the_settings_allow()
    {
        _client.WriteConfig("""{"providers":{"openrouter":{"rate_limits":{"max_parallel":1,"requests_per_minute":2}}}}""");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        var seconds = new List<double>();
        broker.Forward = _ =>
        {
            lock (seconds)
            {
                seconds.Add(TimeSpan.FromTicks(_client.Clock.GetTimestamp()).TotalSeconds);
                return seconds.Count == 3 ? Busy(5) : FakeBroker.Noul(0.9);
            }
        };

        Assert.Equal(ExitCodes.Success, Ask(Questions(5)).ExitCode);

        // The question that was limited counts twice.
        Assert.Equal(6, seconds.Count);
        Assert.All(seconds.Zip(seconds.Skip(2)), pair => Assert.True(pair.Second - pair.First >= 60, string.Join(' ', seconds)));
    }

    [Fact]
    public async Task A_question_that_was_lost_with_its_broker_is_sent_once_more_and_counts_twice()
    {
        _client.WriteConfig("""{"rate_limits":{"max_parallel":1,"requests_per_minute":1}}""");
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        var seconds = new List<double>();
        broker.Forward = _ =>
        {
            seconds.Add(TimeSpan.FromTicks(_client.Clock.GetTimestamp()).TotalSeconds);
            return seconds.Count == 1 ? null : FakeBroker.Noul(0.9);
        };

        var batch = Ask(Questions(2));

        Assert.Equal(ExitCodes.Success, batch.ExitCode);
        Assert.Equal(["q1", "q1", "q2"], broker.Forwarded.Select(QuestionIn));
        Assert.Equal([0, 60, 120], seconds.Select(second => (int)second));
    }

    [Fact]
    public async Task A_local_endpoint_answers_a_batch_without_a_broker()
    {
        await using var endpoint = await FakeUpstream.StartAsync();
        endpoint.Respond = _ => new FakeResponse(200, """{"answers":{"answer":{"type":"noul","noul":0.8}}}""");
        Declare(endpoint.Origin);

        var batch = Ask(Questions(4), "--provider", "sample-local");

        Assert.Equal(ExitCodes.Success, batch.ExitCode);
        Assert.All(batch.Lines, line => Assert.Equal("sample-local", (string)line["answer"]!["provider"]!));
        Assert.Equal(4, endpoint.Requests.Count);
    }

    [Fact]
    public void A_local_endpoint_that_does_not_run_is_a_failure_of_each_question()
    {
        using var refused = new RefusedPort();
        Declare(refused.Origin);

        var batch = Ask(Questions(2), "--provider", "sample-local");

        Assert.Equal(ExitCodes.UpstreamFailed, batch.ExitCode);
        Assert.Equal(["q1 40 unreachable", "q2 40 unreachable"], batch.Outcomes.Order());
    }

    private static FakeResponse Busy(int retryAfter) => new(429, "{}")
    {
        Headers = new Dictionary<string, string> { ["Retry-After"] = $"{retryAfter}" },
    };

    private static string[] Questions(int count) => [.. Enumerable.Range(1, count).Select(number => Question($"q{number}"))];

    /// <summary>The text of the question is its id, so that the fake broker can tell the questions apart.</summary>
    private static string Question(string id, string? model = null, string state = "sample") => JsonSerializer.Serialize(
        model is null
            ? (object)new { id, kind = "noul", question = id, state }
            : new { id, kind = "noul", question = id, state, model });

    private static string QuestionIn(RecordedRequest request) =>
        (string)JsonNode.Parse(request.Body)!["questions"]!["answer"]!["instructions"]!;

    private static string ModelIn(RecordedRequest request) => (string)JsonNode.Parse(request.Body)!["model"]!;

    private void Declare(string origin) => _client.WriteConfig(
        $$"""{"local_endpoints":[{"name":"sample-local","origin":"{{origin}}","format":"systemone"}]}""");

    /// <summary>Each pause may be up to a second longer.</summary>
    private void AssertPauses(params int[] seconds)
    {
        Assert.Equal(seconds, _client.Pauses.Select(pause => (int)pause.TotalSeconds));
    }

    private BatchResult Ask(string[] questions, params string[] options) =>
        new(_client.RunWithInput(string.Join('\n', questions), ["decide-batch", .. options]));

    private sealed class BatchResult(ClientResult result)
    {
        public int ExitCode => result.ExitCode;

        public string Output => result.Output;

        public string Error { get; } = result.Error.ReplaceLineEndings("\n");

        public IReadOnlyList<JsonObject> Lines { get; } =
        [
            .. result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(line => JsonNode.Parse(line)!.AsObject()),
        ];

        /// <summary>The id of each line, and for a failure its exit code and its reason.</summary>
        public IReadOnlyList<string> Outcomes =>
        [
            .. Lines.Select(line => line["error"] is { } error ? $"{line["id"]} {error["exit_code"]} {error["reason"]}" : $"{line["id"]}"),
        ];

        public JsonObject ErrorOf(string id) => Lines.Single(line => (string)line["id"]! == id)["error"]!.AsObject();
    }
}
