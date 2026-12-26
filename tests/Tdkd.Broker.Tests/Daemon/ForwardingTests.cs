using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Update;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

public sealed class ForwardingTests
{
    [Fact]
    public async Task The_upstream_request_carries_the_body_and_the_real_key_and_nothing_else_of_the_client()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));
        var clientKey = SentinelKey.Create();

        var answer = await broker.ForwardAsync(
            """{"model":"sample-1","state":"sample"}""",
            headers: new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {clientKey.Value}",
                ["x-api-key"] = clientKey.Value,
                ["x-goog-api-key"] = clientKey.Value,
                ["Cookie"] = "sample=1",
                ["X-Sample"] = "1",
                ["X-Forwarded-Host"] = "sample.example",
            });

        var sent = Assert.Single(upstream.Requests);
        Assert.Equal(200, answer.Status);
        Assert.Equal(("POST", BrokerWorld.Path, """{"model":"sample-1","state":"sample"}"""), (sent.Method, sent.Target, sent.BodyText));
        Assert.Equal($"Bearer {world.Key.Value}", sent.Headers["Authorization"]);
        Assert.Equal(
            ["Accept-Encoding", "Authorization", "Content-Length", "Content-Type", "Host", "User-Agent"],
            sent.Headers.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal("identity", sent.Headers["Accept-Encoding"]);
        Assert.False(clientKey.IsIn(string.Join('\n', sent.Headers.Values)), "A header of the client reached the upstream");
    }

    [Fact]
    public async Task A_route_without_a_body_is_sent_as_such()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin, models: ["sample-1"])));

        var answer = await broker.ForwardAsync("", method: "GET", path: "/v1/models");
        var withBody = await broker.ForwardAsync("{}", method: "GET", path: "/v1/models");

        var sent = Assert.Single(upstream.Requests);
        Assert.Equal((200, "GET", "/v1/models", ""), (answer.Status, sent.Method, sent.Target, sent.BodyText));
        Assert.Equal(BrokerErrorCodes.InvalidRequest, withBody.Error);
    }

    [Fact]
    public async Task Only_status_body_and_harmless_headers_of_the_upstream_come_back()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(429, """{"error":"sample"}""")
        {
            Headers = new Dictionary<string, string>
            {
                ["Retry-After"] = "3",
                ["X-Tdkd-Error"] = BrokerErrorCodes.BudgetExhausted,
                ["X-Tdkd-Protocol"] = "9",
                ["Set-Cookie"] = "sample=1",
                ["X-Sample"] = "1",
                ["Location"] = "https://sample.example/",
            },
        };
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal((429, null, """{"error":"sample"}"""), (answer.Status, answer.Error, answer.Body));
        Assert.Equal(
            ["Content-Length", "Content-Type", "Date", "Retry-After", BrokerProtocol.VersionHeader],
            answer.Headers.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(("3", BrokerProtocol.Version), (answer.Headers["Retry-After"], answer.Headers[BrokerProtocol.VersionHeader]));
    }

    [Theory]
    [InlineData("/v1/systemone/")]
    [InlineData("/v1/../v1/systemone")]
    [InlineData("/v1/./systemone")]
    [InlineData("/v1/systemon%65")]
    [InlineData("/V1/systemone")]
    [InlineData("//v1/systemone")]
    [InlineData("/v1/systemone?sample=1")]
    [InlineData("//sample.example/v1/systemone")]
    [InlineData("https://sample.example/v1/systemone")]
    [InlineData("/v1/decisions")]
    public async Task A_path_that_is_not_listed_is_refused_before_anything_leaves(string path)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync(path: path);
        var wrongMethod = await broker.ForwardAsync(method: "PUT");

        Assert.Equal((403, BrokerErrorCodes.RouteNotAllowed), (answer.Status, answer.Error));
        Assert.Equal((403, BrokerErrorCodes.RouteNotAllowed), (wrongMethod.Status, wrongMethod.Error));
        Assert.Empty(upstream.Requests);
    }

    [Theory]
    [InlineData(204)]
    [InlineData(304)]
    [InlineData(202)]
    public async Task An_answer_without_a_body_is_passed_back_as_it_is(int status)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(status, "");
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal((status, null, ""), (answer.Status, answer.Error, answer.Body));
        Assert.Equal(1, (await broker.StatusAsync()).Profiles[0].Bindings[0].Budget.RequestsUsed);
    }

    [Fact]
    public async Task A_redirect_is_passed_back_and_not_followed()
    {
        await using var elsewhere = await FakeUpstream.StartAsync();
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(307, "")
        {
            Headers = new Dictionary<string, string> { ["Location"] = $"{elsewhere.Origin}{BrokerWorld.Path}" },
        };
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal(307, answer.Status);
        Assert.False(answer.Headers.ContainsKey("Location"));
        Assert.Single(upstream.Requests);
        Assert.Empty(elsewhere.Requests);
    }

    [Fact]
    public async Task A_profile_that_is_not_unlocked_gets_its_own_error_and_sends_nothing()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var vault = world.Vault(world.ProfileFor(upstream.Origin), world.ProfileFor(upstream.Origin, name: "sample-work"));
        var broker = await world.UnlockAsync(vault, new UnlockOptions([BrokerWorld.Profile], false, []));

        var locked = await broker.ForwardAsync(profile: "sample-work");
        var unknownProfile = await broker.ForwardAsync(profile: "sample");
        var unknownBinding = await broker.ForwardAsync(binding: "openrouter");

        Assert.Equal((403, BrokerErrorCodes.ProfileNotUnlocked), (locked.Status, locked.Error));
        Assert.Equal((404, BrokerErrorCodes.ProfileNotFound), (unknownProfile.Status, unknownProfile.Error));
        Assert.Equal((404, BrokerErrorCodes.BindingNotFound), (unknownBinding.Status, unknownBinding.Error));
        Assert.Empty(upstream.Requests);
        Assert.Equal(["sample-work", null, BrokerWorld.Profile], world.AuditEntries.Skip(1).Select(Text("profile")));
    }

    [Theory]
    [InlineData("""{"model":"sample-1"}""", true)]
    [InlineData("""{"state":"x","model":"sample-1"}""", true)]
    [InlineData("""{"mod\u0065l":"sample-1"}""", true)]
    [InlineData("""{"model":"sample-2"}""", false)]
    [InlineData("""{"model":"Sample-1"}""", false)]
    [InlineData("""{"state":"x"}""", false)]
    [InlineData("""{"model":"sample-1","model":"sample-2"}""", false)]
    [InlineData("""{"model":"sample-2","model":"sample-1"}""", false)]
    [InlineData("""{"model":"sample-1","mod\u0065l":"sample-2"}""", false)]
    [InlineData("""{"model":["sample-1"]}""", false)]
    [InlineData("""{"input":{"model":"sample-1"}}""", false)]
    [InlineData("""{"model":"sample-1"} {"model":"sample-2"}""", false)]
    [InlineData("""[{"model":"sample-1"}]""", false)]
    [InlineData("model=sample-1", false)]
    [InlineData("", false)]
    public async Task With_a_model_list_only_a_body_that_names_one_listed_model_goes_out(string body, bool allowed)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin, models: ["sample-1"])));

        var answer = await broker.ForwardAsync(body);

        Assert.Equal(allowed ? null : BrokerErrorCodes.ModelNotAllowed, answer.Error);
        Assert.Equal(allowed ? 200 : 403, answer.Status);
        Assert.Equal(allowed ? 1 : 0, upstream.Requests.Count);
    }

    [Fact]
    public async Task Without_a_model_list_the_body_is_passed_on_as_it_is()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        await broker.ForwardAsync("not json");

        Assert.Equal("not json", Assert.Single(upstream.Requests).BodyText);
    }

    [Fact]
    public async Task Requests_that_arrive_together_cannot_pass_the_request_limit()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, "{}") { Delay = TimeSpan.FromMilliseconds(100) };
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(
            world.Vault(world.ProfileFor(upstream.Origin, budget: new BudgetLimit(3, null))));

        var answers = await Task.WhenAll(Enumerable.Range(0, 16).Select(_ => broker.ForwardAsync()));

        Assert.Equal(3, answers.Count(answer => answer.Status == 200));
        Assert.Equal(13, answers.Count(answer => (answer.Status, answer.Error) == (429, BrokerErrorCodes.BudgetExhausted)));
        Assert.Equal(3, upstream.Requests.Count);
        Assert.Equal(3, (await broker.StatusAsync()).Profiles[0].Bindings[0].Budget.RequestsUsed);
    }

    [Fact]
    public async Task Input_tokens_are_added_after_the_answer_and_checked_before_the_next_request()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, """{"usage":{"input_tokens":7,"output_tokens":90}}""");
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(
            world.Vault(world.ProfileFor(upstream.Origin, budget: new BudgetLimit(null, 10))));

        var first = await broker.ForwardAsync();
        var crossing = await broker.ForwardAsync();
        var refused = await broker.ForwardAsync();

        Assert.Equal((200, 200), (first.Status, crossing.Status));
        Assert.Equal((429, BrokerErrorCodes.BudgetExhausted), (refused.Status, refused.Error));
        Assert.Equal(2, upstream.Requests.Count);
        var budget = (await broker.StatusAsync()).Profiles[0].Bindings[0].Budget;
        Assert.Equal((2, 14, 10), (budget.RequestsUsed, budget.InputTokensUsed, budget.InputTokensLimit));
        Assert.Equal([7, 7], world.AuditEntries.Skip(1).Take(2).Select(entry => entry.GetProperty("input_tokens").GetInt64()));
    }

    [Theory]
    [InlineData("""{"result":{"answers":{},"usage":{"input_tokens":5}},"success":true}""", 5, "reported")]
    [InlineData("""{"answers":{}}""", 0, "unknown")]
    [InlineData("""{"usage":{"input_tokens":"many"}}""", 0, "unknown")]
    [InlineData("""{"usage":{"input_tokens":-4}}""", 0, "unknown")]
    [InlineData("not json", 0, "unknown")]
    public async Task An_answer_without_a_readable_count_still_counts_as_a_request(string answer, long tokens, string usage)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, answer);
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var passedOn = await broker.ForwardAsync();

        var budget = (await broker.StatusAsync()).Profiles[0].Bindings[0].Budget;
        Assert.Equal((200, answer), (passedOn.Status, passedOn.Body));
        Assert.Equal((1, tokens), (budget.RequestsUsed, budget.InputTokensUsed));
        Assert.Equal(usage, world.AuditEntries[1].GetProperty("usage").GetString());
        Assert.Equal(usage == "reported", world.AuditEntries[1].TryGetProperty("input_tokens", out _));
    }

    [Fact]
    public async Task A_call_must_speak_the_protocol_version_and_be_one_of_the_three_calls()
    {
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor("http://127.0.0.1:9")));

        var noVersion = await broker.SendAsync(new HttpRequestMessage(HttpMethod.Get, BrokerProtocol.StatusPath), version: null);
        var otherVersion = await broker.SendAsync(new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.LockPath), version: "2");
        var unknown = await broker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/unlock"));
        var wrongMethod = await broker.SendAsync(new HttpRequestMessage(HttpMethod.Get, BrokerProtocol.LockPath));
        var noHeaders = await broker.SendAsync(new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.ForwardPath));

        Assert.Equal((400, BrokerErrorCodes.ProtocolMismatch), (noVersion.Status, noVersion.Error));
        Assert.Equal((400, BrokerErrorCodes.ProtocolMismatch), (otherVersion.Status, otherVersion.Error));
        Assert.Equal((400, BrokerErrorCodes.InvalidRequest), (unknown.Status, unknown.Error));
        Assert.Equal((400, BrokerErrorCodes.InvalidRequest), (wrongMethod.Status, wrongMethod.Error));
        Assert.Equal((400, BrokerErrorCodes.InvalidRequest), (noHeaders.Status, noHeaders.Error));
        Assert.All(
            [noVersion, otherVersion, unknown, wrongMethod, noHeaders],
            answer => Assert.Equal(BrokerProtocol.Version, answer.Headers[BrokerProtocol.VersionHeader]));
        Assert.NotEmpty((await broker.StatusAsync()).Profiles);
    }

    [Fact]
    public async Task An_upstream_certificate_is_accepted_only_from_the_authority_stored_with_the_endpoint()
    {
        using var authority = new TestCertificateAuthority();
        using var otherAuthority = new TestCertificateAuthority();
        using var certificate = authority.IssueServerCertificate();
        await using var upstream = await FakeUpstream.StartAsync(certificate);
        await using var world = new BrokerWorld();
        var vault = world.Vault(
            world.ProfileFor(upstream.Origin, caPem: authority.CertificatePem),
            world.ProfileFor(upstream.Origin, name: "sample-work", caPem: otherAuthority.CertificatePem));
        var broker = await world.UnlockAsync(vault, new UnlockOptions([], true, []));

        var trusted = await broker.ForwardAsync();
        var mistrusted = await broker.ForwardAsync(profile: "sample-work");

        Assert.Equal(200, trusted.Status);
        Assert.Equal((502, BrokerErrorCodes.UpstreamTlsFailed), (mistrusted.Status, mistrusted.Error));
        Assert.Single(upstream.Requests);
    }

    /// <summary>Windows has an authority only after somebody needed it, so the user learns how to get one.</summary>
    [Fact]
    public async Task Only_where_Windows_chooses_the_authorities_the_error_says_how_to_get_a_missing_one()
    {
        using var authority = new TestCertificateAuthority();
        using var otherAuthority = new TestCertificateAuthority();
        await using var upstream = await FakeUpstream.StartAsync(authority.IssueServerCertificate());
        await using var world = new BrokerWorld();
        var vault = world.Vault(
            world.ProfileFor(upstream.Origin),
            world.ProfileFor(upstream.Origin, name: "sample-work", caPem: otherAuthority.CertificatePem));
        var broker = await world.UnlockAsync(
            vault,
            new UnlockOptions([], true, []),
            adjust: environment => environment with
            {
                SystemRoots = () => [X509Certificate2.CreateFromPem(otherAuthority.CertificatePem)],
            });

        var ofSystem = await broker.ForwardAsync();
        var ofEndpoint = await broker.ForwardAsync(profile: "sample-work");

        Assert.All([ofSystem, ofEndpoint], answer => Assert.Equal(BrokerErrorCodes.UpstreamTlsFailed, answer.Error));
        Assert.Equal(
            OperatingSystem.IsWindows(),
            ofSystem.Body.Contains($"Invoke-WebRequest -UseBasicParsing {upstream.Origin}", StringComparison.Ordinal));
        Assert.Equal(OperatingSystem.IsWindows(), ofSystem.Body.Contains("tdkd-broker unlock", StringComparison.Ordinal));
        Assert.DoesNotContain("Invoke-WebRequest", ofEndpoint.Body);
    }

    /// <summary>
    /// Every way a forward can end badly, with a key that would be recognized anywhere: in what the client gets back, in
    /// the audit log, and on the terminal.
    /// </summary>
    [Theory]
    [InlineData("401")]
    [InlineData("402")]
    [InlineData("403")]
    [InlineData("404")]
    [InlineData("429")]
    [InlineData("500")]
    [InlineData("503")]
    [InlineData("tls")]
    [InlineData("timeout")]
    [InlineData("unreachable")]
    [InlineData("response-too-large")]
    [InlineData("request-too-large")]
    [InlineData("connection-cut")]
    public async Task No_failure_puts_the_key_or_the_request_into_an_answer_or_a_log(string failure)
    {
        using var authority = new TestCertificateAuthority();
        using var otherAuthority = new TestCertificateAuthority();
        using var certificate = authority.IssueServerCertificate();
        await using var upstream = await FakeUpstream.StartAsync(failure == "tls" ? certificate : null);
        upstream.Respond = _ => failure switch
        {
            "timeout" => new FakeResponse(200, "{}") { Delay = TimeSpan.FromSeconds(30) },
            "response-too-large" => new FakeResponse(200, new string('x', 100_000)),
            _ when int.TryParse(failure, out var status) => new FakeResponse(status, """{"error":{"message":"sample refusal"}}"""),
            _ => new FakeResponse(200, "{}"),
        };
        using var refused = new RefusedPort();
        var origin = failure switch
        {
            "unreachable" => refused.Origin,
            "connection-cut" => await StartCuttingServerAsync(),
            _ => upstream.Origin,
        };
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(
            world.Vault(world.ProfileFor(origin, caPem: failure == "tls" ? otherAuthority.CertificatePem : null)),
            adjust: environment => environment with
            {
                Limits = environment.Limits with { UpstreamTimeout = TimeSpan.FromMilliseconds(failure == "timeout" ? 300 : 10_000) },
            });
        var inBody = SentinelKey.Create();
        var inHeader = SentinelKey.Create();
        var body = $$"""{"model":"sample-1","state":"{{inBody.Value}}{{(failure == "request-too-large" ? new string('x', 100_000) : "")}}"}""";

        var answer = await broker.ForwardAsync(body, headers: new Dictionary<string, string> { ["X-Sample"] = inHeader.Value });

        var (status, error) = failure switch
        {
            "tls" => (502, BrokerErrorCodes.UpstreamTlsFailed),
            "timeout" => (504, BrokerErrorCodes.UpstreamTimeout),
            "unreachable" or "connection-cut" => (502, BrokerErrorCodes.UpstreamUnreachable),
            "response-too-large" => (502, BrokerErrorCodes.UpstreamResponseTooLarge),
            "request-too-large" => (413, BrokerErrorCodes.RequestTooLarge),
            _ => (int.Parse(failure), null),
        };
        Assert.Equal((status, error), (answer.Status, answer.Error));

        var outputs = answer.Everything + world.AuditText + broker.Terminal.Screen;
        Assert.False(world.Key.IsIn(outputs), "The key is in an answer or a log");
        Assert.False(world.Passphrase.IsIn(outputs), "The passphrase is in an answer or a log");
        Assert.False(inBody.IsIn(world.AuditText + broker.Terminal.Screen), "The request body is in a log");
        Assert.False(inHeader.IsIn(world.AuditText + broker.Terminal.Screen), "A request header is in a log");
        Assert.DoesNotContain("sample refusal", world.AuditText);

        var entry = world.AuditEntries[1];
        Assert.Equal(
            ("forward", BrokerWorld.Profile, BrokerWorld.Endpoint, "POST", BrokerWorld.Path),
            (Text("event")(entry), Text("profile")(entry), Text("binding")(entry), Text("method")(entry), Text("path")(entry)));
        Assert.Equal(error, Text("error")(entry));
        Assert.Equal(Environment.ProcessId, entry.GetProperty("caller_pid").GetInt32());
        Assert.Equal(OperatingSystem.IsWindows() ? null : Environment.CurrentDirectory, Text("caller_cwd")(entry));
        string[] fields =
            ["binding", "caller_cwd", "caller_pid", "error", "event", "input_tokens", "method", "model", "path", "profile", "time", "upstream_status", "usage"];
        Assert.Empty(entry.EnumerateObject().Select(property => property.Name).Except(fields));
    }

    [Theory]
    [InlineData(401, "{\"error\":\"unknown key KEY\"}")]
    [InlineData(200, "Authorization: Bearer KEY")]
    [InlineData(200, "KEY")]
    [InlineData(400, "{\"error\":{\"message\":\"line\\nESCAPED\"}}")]
    public async Task An_answer_that_repeats_the_key_is_withheld(int status, string body)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var escaped = world.Key.Value.Replace("-", "\\u002d", StringComparison.Ordinal);
        upstream.Respond = _ => new FakeResponse(
            status, body.Replace("KEY", world.Key.Value, StringComparison.Ordinal).Replace("ESCAPED", escaped, StringComparison.Ordinal));
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal((502, BrokerErrorCodes.UpstreamResponseWithheld), (answer.Status, answer.Error));
        Assert.False(world.Key.IsIn(answer.Everything), "The key reached the client");
        Assert.False(world.Key.IsIn(world.AuditText), "The key is in the audit log");
        Assert.Equal(status, world.AuditEntries[1].GetProperty("upstream_status").GetInt32());
    }

    [Theory]
    [InlineData("gzip", "gzip")]
    [InlineData("gzip", null)]
    [InlineData("br", "br")]
    [InlineData("utf-16", null)]
    [InlineData("plain", "sample-coding")]
    public async Task An_answer_that_cannot_be_searched_for_the_key_is_withheld(string form, string? contentEncoding)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        upstream.Respond = _ => new FakeResponse(200, "")
        {
            BinaryBody = Encode($$"""{"error":"unknown key {{world.Key.Value}}"}""", form),
            Headers = contentEncoding is null
                ? new Dictionary<string, string>()
                : new Dictionary<string, string> { ["Content-Encoding"] = contentEncoding },
        };
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal((502, BrokerErrorCodes.UpstreamResponseWithheld), (answer.Status, answer.Error));
        Assert.DoesNotContain("Content-Encoding", answer.Headers.Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Content-Type", "application/json; sample=KEY", "application/json")]
    [InlineData("Content-Type", "text/KEY", "application/octet-stream")]
    [InlineData("Retry-After", "KEY", "application/json")]
    public async Task No_header_of_the_upstream_is_repeated(string header, string value, string contentType)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        upstream.Respond = _ => new FakeResponse(429, "{}")
        {
            Headers = new Dictionary<string, string>
            {
                [header] = value.Replace("KEY", world.Key.Value, StringComparison.Ordinal),
            },
        };
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.Equal((429, null, "{}"), (answer.Status, answer.Error, answer.Body));
        Assert.Equal(contentType, answer.Headers["Content-Type"]);
        Assert.DoesNotContain("Retry-After", answer.Headers.Keys, StringComparer.OrdinalIgnoreCase);
        Assert.False(world.Key.IsIn(answer.Everything), "The key reached the client");
    }

    [Fact]
    public async Task A_date_to_retry_at_is_passed_on_as_seconds()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(503, "{}")
        {
            Headers = new Dictionary<string, string>
            {
                ["Retry-After"] = DateTimeOffset.UtcNow.AddHours(1).ToString("R", CultureInfo.InvariantCulture),
            },
        };
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var answer = await broker.ForwardAsync();

        Assert.InRange(int.Parse(answer.Headers["Retry-After"], CultureInfo.InvariantCulture), 3500, 3600);
    }

    /// <summary>OpenRouter limits its free models by the minute and names the end of that minute only here.</summary>
    [Fact]
    public async Task The_end_of_a_rate_limit_is_passed_on_as_seconds_when_the_upstream_names_no_pause()
    {
        var answer = await AskLimitedAsync(429, DateTimeOffset.UtcNow.AddMinutes(10));

        Assert.InRange(int.Parse(answer.Headers["Retry-After"], CultureInfo.InvariantCulture), 550, 600);
        Assert.DoesNotContain("X-RateLimit-Reset", answer.Headers.Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("30", "30")]
    [InlineData("0", "600")]
    [InlineData("sample", "600")]
    public async Task A_pause_that_the_upstream_names_counts_before_the_end_of_its_rate_limit(string retryAfter, string expected)
    {
        var answer = await AskLimitedAsync(429, DateTimeOffset.UtcNow.AddMinutes(10), retryAfter);

        Assert.InRange(
            int.Parse(expected, CultureInfo.InvariantCulture) - int.Parse(answer.Headers["Retry-After"], CultureInfo.InvariantCulture),
            0,
            50);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sample")]
    [InlineData("-1")]
    [InlineData("1e13")]
    [InlineData("1767000000")] // A time in seconds, which is long past when it is read as milliseconds.
    [InlineData("1000")]
    [InlineData("253402300800000")] // After the last day that a date can have.
    [InlineData("99999999999999999999")]
    public async Task An_end_of_a_rate_limit_that_is_no_time_to_come_is_ignored(string reset)
    {
        var answer = await AskLimitedAsync(429, reset);

        Assert.Equal(429, answer.Status);
        Assert.DoesNotContain("Retry-After", answer.Headers.Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(503)]
    public async Task The_end_of_a_rate_limit_counts_only_when_the_request_was_limited(int status)
    {
        var answer = await AskLimitedAsync(status, DateTimeOffset.UtcNow.AddMinutes(10));

        Assert.DoesNotContain("Retry-After", answer.Headers.Keys, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(BrokerProtocol.ProfileHeader)]
    [InlineData(BrokerProtocol.BindingHeader)]
    [InlineData(BrokerProtocol.UpstreamMethodHeader)]
    [InlineData(BrokerProtocol.UpstreamPathHeader)]
    public async Task What_a_caller_puts_into_a_routing_header_is_neither_logged_nor_repeated(string header)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));
        var pasted = SentinelKey.Create();
        var value = header == BrokerProtocol.UpstreamPathHeader ? $"/{pasted.Value}" : pasted.Value;

        var answer = await broker.ForwardAsync(
            profile: header == BrokerProtocol.ProfileHeader ? value : BrokerWorld.Profile,
            binding: header == BrokerProtocol.BindingHeader ? value : BrokerWorld.Endpoint,
            method: header == BrokerProtocol.UpstreamMethodHeader ? value : "POST",
            path: header == BrokerProtocol.UpstreamPathHeader ? value : BrokerWorld.Path);

        Assert.NotNull(answer.Error);
        Assert.False(pasted.IsIn(answer.Everything), "The broker repeated a header value");
        Assert.False(pasted.IsIn(world.AuditText), "A header value is in the audit log");
        Assert.Empty(upstream.Requests);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public void Only_the_user_who_runs_the_broker_is_admitted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows names the account of a caller, which has its own test");
        var own = UnixFile.CurrentUser;

        Assert.True(new SocketPeer(Environment.ProcessId, own).IsThisUser);
        Assert.False(new SocketPeer(Environment.ProcessId, own + 1).IsThisUser);
        Assert.False(new SocketPeer(1, own == 0 ? 1000u : 0u).IsThisUser);
    }

    private static Func<System.Text.Json.JsonElement, string?> Text(string property) =>
        entry => entry.TryGetProperty(property, out var value) ? value.GetString() : null;

    /// <summary>An upstream that reads the request and closes the connection in the middle of its answer.</summary>
    private static async Task<string> StartCuttingServerAsync()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(async () =>
        {
            using (listener)
            {
                using var connection = await listener.AcceptTcpClientAsync();
                var stream = connection.GetStream();
                _ = await stream.ReadAsync(new byte[4096]);
                await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 1000\r\n\r\npartial"u8.ToArray());
            }
        });
        await Task.Yield();
        return $"http://127.0.0.1:{port}";
    }

    private static Task<BrokerAnswer> AskLimitedAsync(int status, DateTimeOffset reset, string? retryAfter = null) =>
        AskLimitedAsync(status, reset.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), retryAfter);

    /// <param name="reset">What the upstream sends as the end of its rate limit.</param>
    private static async Task<BrokerAnswer> AskLimitedAsync(int status, string reset, string? retryAfter = null)
    {
        await using var upstream = await FakeUpstream.StartAsync();
        var headers = new Dictionary<string, string> { ["X-RateLimit-Reset"] = reset };
        if (retryAfter is not null)
        {
            headers["Retry-After"] = retryAfter;
        }

        upstream.Respond = _ => new FakeResponse(status, "{}") { Headers = headers };
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));
        return await broker.ForwardAsync();
    }

    private static byte[] Encode(string text, string form)
    {
        if (form == "utf-16")
        {
            return Encoding.Unicode.GetBytes(text);
        }

        var plain = Encoding.UTF8.GetBytes(text);
        if (form == "plain")
        {
            return plain;
        }

        using var compressed = new MemoryStream();
        using (Stream encoder = form == "br"
            ? new BrotliStream(compressed, CompressionLevel.Optimal)
            : new GZipStream(compressed, CompressionLevel.Optimal))
        {
            encoder.Write(plain);
        }

        return compressed.ToArray();
    }
}
