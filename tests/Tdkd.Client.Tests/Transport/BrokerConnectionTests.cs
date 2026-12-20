using System.Diagnostics;
using System.Net.Sockets;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Tests.Transport;

public sealed class BrokerConnectionTests : IDisposable
{
    private static readonly string[] Ask = ["is", "--question", "Sample?", "--profile", "sample-dev"];

    private readonly ClientHarness _client = new();

    public void Dispose() => _client.Dispose();

    [Fact]
    public async Task A_call_names_the_profile_the_binding_and_the_route_and_passes_the_body_on()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        var request = Assert.Single(broker.Forwarded);
        Assert.Equal("POST", request.Method);
        Assert.Equal("1", request.Headers[BrokerProtocol.VersionHeader]);
        Assert.Equal("sample-dev", request.Headers[BrokerProtocol.ProfileHeader]);
        Assert.Equal("openrouter", request.Headers[BrokerProtocol.BindingHeader]);
        Assert.Equal("POST", request.Headers[BrokerProtocol.UpstreamMethodHeader]);
        Assert.Equal("/api/v1/decisions", request.Headers[BrokerProtocol.UpstreamPathHeader]);
        Assert.Equal("application/json", request.Headers["Content-Type"]);
        Assert.Equal(
            """{"model":"typesafe/jev-1.16","state":"Sample?","questions":{"answer":{"type":"noul","instructions":"Sample?"}}}""",
            request.BodyText);
    }

    [Fact]
    public async Task A_route_with_an_account_id_is_sent_with_its_placeholder()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Status = FakeBroker.StatusWith(
            FakeBroker.ProfileWith("sample-dev", FakeBroker.Binding(ProviderNames.Cloudflare)));

        Assert.Equal(ExitCodes.Success, _client.Run(Ask).ExitCode);

        Assert.Equal(
            "/client/v4/accounts/{account_id}/ai/run/@cf/cloudflare/clef-2",
            Assert.Single(broker.Forwarded).Headers[BrokerProtocol.UpstreamPathHeader]);
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_listener_of_another_user()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix sockets only");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(_client.UserSocket));
        listener.Listen();
        var received = CountBytesAsync(listener);
        _client.Trust = new BrokerTrust(ClientHarness.CurrentUser + 1, serviceUser: null);

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Contains("is not served by your own user", result.Error);
        Assert.Equal(0, await received);
        Assert.Empty(_client.Pauses);
    }

    [Fact]
    public async Task An_untrusted_service_socket_is_not_skipped_in_favor_of_the_user_socket()
    {
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        UseBothSockets();
        _client.Trust = new BrokerTrust(ClientHarness.CurrentUser, serviceUser: ClientHarness.CurrentUser + 1);
        Assert.SkipWhen(ClientHarness.CurrentUser == 0, "Root may serve the service socket");

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Empty(service.Requests);
        Assert.Empty(user.Requests);
    }

    [Fact]
    public async Task The_service_comes_before_the_broker_of_the_user()
    {
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        UseBothSockets();
        _client.Trust = new BrokerTrust(ClientHarness.CurrentUser, serviceUser: ClientHarness.CurrentUser);

        Assert.Equal(ExitCodes.Success, _client.Run(Ask).ExitCode);

        Assert.Single(service.Forwarded);
        Assert.Empty(user.Requests);
    }

    [Fact]
    public async Task Without_a_service_the_broker_of_the_user_is_used()
    {
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        UseBothSockets();

        Assert.Equal(ExitCodes.Success, _client.Run(Ask).ExitCode);

        Assert.Single(user.Forwarded);
    }

    [Fact]
    public void A_missing_broker_is_looked_for_twice()
    {
        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Contains("Ask the user to run 'tdkd-broker unlock' in their own terminal", result.Error);
        Assert.Equal([TimeSpan.FromMilliseconds(250)], _client.Pauses);
    }

    [Fact]
    public void A_socket_that_a_dead_broker_left_behind_counts_as_not_running()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix sockets only");
        using (var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            // .NET removes the file it bound when it closes the socket, so the leftover gets its name by renaming.
            listener.Bind(new UnixDomainSocketEndPoint(_client.ServiceSocket));
            listener.Listen();
            File.Move(_client.ServiceSocket, _client.UserSocket);
        }

        Assert.True(File.Exists(_client.UserSocket));
        Assert.Equal(ExitCodes.BrokerLocked, _client.Run(Ask).ExitCode);
    }

    [Fact]
    public void A_service_that_does_not_run_is_reported_with_the_command_that_starts_it()
    {
        UseBothSockets();
        _client.HasService = true;
        var state = $"not answering, although the broker service is installed. {Guidance.RestartService(_client.User.Os)}";

        var asked = _client.Run(Ask);
        var status = _client.Run("status");

        Assert.Equal(ExitCodes.BrokerLocked, asked.ExitCode);
        Assert.Contains($"the broker is {state}", asked.Error);
        Assert.Equal(ExitCodes.Success, status.ExitCode);
        Assert.Contains($"broker: {state}", status.Output);
    }

    [Fact]
    public async Task A_service_that_hangs_ends_the_call_in_time_and_is_reported_in_the_same_way()
    {
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        service.IsFrozen = true;
        UseBothSockets();
        _client.Trust = new BrokerTrust(ClientHarness.CurrentUser, serviceUser: ClientHarness.CurrentUser);
        _client.HasService = true;
        var watch = Stopwatch.StartNew();

        var result = _client.Run(Ask);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"It took {watch.Elapsed}");
        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Contains("something listens on its socket but does not answer", result.Error);
        Assert.Contains(Guidance.RestartService(_client.User.Os), result.Error);
    }

    /// <summary>The user works with a broker of their own here, so to start the service again is not what helps.</summary>
    [Fact]
    public async Task A_broker_of_the_user_that_ends_is_not_mistaken_for_the_service()
    {
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        user.Forward = _ => null;
        UseBothSockets();
        _client.HasService = true;

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Contains($"it closed the connection. {Guidance.Unlock}", result.Error);
        Assert.DoesNotContain("starts the service again", result.Error);
    }

    [Fact]
    public async Task A_service_that_excludes_this_user_is_named_when_there_is_no_other_broker()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix sockets only");
        Assert.SkipWhen(ClientHarness.CurrentUser == 0, "Root may open every socket");
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        UseBothSockets();
        MakeUnreachable(_client.ServiceSocket);
        _client.HasService = true;

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Contains($"this user may not use the socket {_client.ServiceSocket}", result.Error);
        Assert.DoesNotContain("starts the service again", result.Error);
        Assert.Empty(service.Requests);
    }

    [Fact]
    public async Task A_service_that_excludes_this_user_does_not_block_the_broker_of_the_user()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix sockets only");
        Assert.SkipWhen(ClientHarness.CurrentUser == 0, "Root may open every socket");
        await using var service = await FakeBroker.StartAsync(_client.ServiceSocket);
        await using var user = await FakeBroker.StartAsync(_client.UserSocket);
        UseBothSockets();
        MakeUnreachable(_client.ServiceSocket);

        Assert.Equal(ExitCodes.Success, _client.Run(Ask).ExitCode);

        Assert.Single(user.Forwarded);
    }

    [Fact]
    public void A_socket_path_that_is_too_long_is_reported_and_not_a_crash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix sockets only");
        _client.Addresses =
            [new BrokerAddress(ProtectionLevel.L1, BrokerTransport.UnixSocket, _client.PathOf(new string('a', 200)))];

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Contains("longer than the system allows", result.Error);
    }

    [Fact]
    public async Task A_call_survives_the_moment_in_which_a_second_unlock_replaces_the_broker()
    {
        var first = await FakeBroker.StartAsync(_client.UserSocket);
        FakeBroker? second = null;
        first.Forward = _ => null;
        _client.OnPause = async () =>
        {
            if (_client.Pauses.Count == 1)
            {
                await first.DisposeAsync();
            }
            else if (_client.Pauses.Count == 3)
            {
                second = await FakeBroker.StartAsync(_client.UserSocket);
            }
        };

        var result = _client.Run(Ask);

        Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error));
        Assert.Equal(3, _client.Pauses.Count);
        Assert.NotNull(second);
        Assert.Single(second.Forwarded);
        await second.DisposeAsync();
    }

    [Fact]
    public async Task A_broker_that_keeps_ending_the_connection_is_given_up_on()
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.Forward = _ => null;

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Equal(5, _client.Pauses.Count);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("2")]
    public async Task Another_protocol_version_is_not_used(string? version)
    {
        await using var broker = await FakeBroker.StartAsync(_client.UserSocket);
        broker.ProtocolVersion = version;

        var result = _client.Run(Ask);

        Assert.Equal(ExitCodes.ProtocolMismatch, result.ExitCode);
        Assert.Empty(broker.Forwarded);
    }

    [Fact]
    public async Task A_program_that_does_not_speak_HTTP_is_not_a_broker()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix sockets only");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(_client.UserSocket));
        listener.Listen();
        var answer = Task.Run(async () =>
        {
            using var connection = await listener.AcceptAsync();
            await connection.SendAsync("sample\r\n\r\n"u8.ToArray());
            connection.Shutdown(SocketShutdown.Send);
            await connection.ReceiveAsync(new byte[4096]);
        }, TestContext.Current.CancellationToken);

        Assert.Equal(ExitCodes.ProtocolMismatch, _client.Run(Ask).ExitCode);
        await answer;
    }

    private void UseBothSockets() => _client.Addresses =
    [
        new BrokerAddress(ProtectionLevel.L2, BrokerTransport.UnixSocket, _client.ServiceSocket),
        .. _client.Addresses,
    ];

    private static void MakeUnreachable(string socketPath)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(socketPath, UnixFileMode.None);
        }
    }

    private static async Task<long> CountBytesAsync(Socket listener)
    {
        using var connection = await listener.AcceptAsync();
        await using var stream = new NetworkStream(connection);
        using var content = new MemoryStream();
        await stream.CopyToAsync(content);
        return content.Length;
    }
}
