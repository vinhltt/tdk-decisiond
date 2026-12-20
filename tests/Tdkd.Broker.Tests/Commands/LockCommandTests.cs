using System.CommandLine;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Tests.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>
/// What lock says when no broker answers. It is the user's way to make sure that no key is in use, so it may say that all is
/// well only when the system leaves no doubt.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class LockCommandTests : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(500);

    private readonly BrokerWorld _world = new();

    public LockCommandTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The pipe of Windows has tests of its own");
        Directory.CreateDirectory(Path.GetDirectoryName(_world.Address)!);
    }

    public ValueTask DisposeAsync() => _world.DisposeAsync();

    [Fact]
    public async Task A_socket_that_a_killed_broker_left_behind_is_no_failure()
    {
        var aside = _world.Address + "2";
        using (var killed = BrokerSocket.Bind(_world.Address))
        {
            killed.Listen();

            // Closing the socket in an orderly way would also remove its file.
            File.Move(_world.Address, aside);
        }

        File.Move(aside, _world.Address);
        await AssertNobodyAnswersAsync();
    }

    /// <summary>It is no failure, but nobody knows whether the keys were wiped, so the user must not read that they were.</summary>
    [Fact]
    public async Task A_broker_that_is_gone_without_an_answer_has_confirmed_nothing()
    {
        using var broker = _world.OccupyUntilLock();

        var (exitCode, output, error) = await RunAsync();

        Assert.Equal((ExitCodes.Success, ""), (exitCode, error));
        Assert.Equal($"No broker answers at {_world.Address} any more, but it did not confirm that its keys are wiped.", output);
    }

    [Fact]
    public async Task A_missing_folder_is_no_failure()
    {
        Directory.Delete(Path.GetDirectoryName(_world.Address)!);

        await AssertNobodyAnswersAsync();
    }

    /// <summary>The system has no room for such a path in a socket, so no program can listen there.</summary>
    [Fact]
    public async Task A_path_that_is_too_long_for_a_socket_is_no_failure()
    {
        var user = _world.UserWithLongAddress();

        var (exitCode, output, error) = await RunAsync(user);

        Assert.Equal((ExitCodes.Success, ""), (exitCode, error));
        Assert.Equal($"No broker answers at {BrokerAddress.ForUser(user).Location}, so nothing was locked.", output);
    }

    [Fact]
    public async Task A_broker_that_hangs_may_still_hold_keys()
    {
        using var hanging = BrokerSocket.Bind(_world.Address);
        hanging.Listen();

        await AssertFailsAsync("does not answer.");
    }

    /// <summary>The system refuses callers at once when too many wait already, which is not the same as nobody listening.</summary>
    [Fact]
    public async Task A_broker_that_hangs_with_a_full_queue_may_still_hold_keys()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "macOS gives the same answer as when nobody listens, so nothing can tell the two apart");
        using var hanging = BrokerSocket.Bind(_world.Address);
        hanging.Listen(0);
        var waiting = new List<Socket>();
        try
        {
            while (true)
            {
                waiting.Add(new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified) { Blocking = false });
                await waiting[^1].ConnectAsync(new UnixDomainSocketEndPoint(_world.Address), TestContext.Current.CancellationToken);
            }
        }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.WouldBlock)
        {
            await AssertFailsAsync("does not answer.");
        }
        finally
        {
            waiting.ForEach(caller => caller.Dispose());
        }
    }

    [Fact]
    public async Task A_socket_that_cannot_be_opened_may_still_belong_to_a_broker()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Nothing keeps root out");
        using var listening = BrokerSocket.Bind(_world.Address);
        listening.Listen();
        File.SetUnixFileMode(_world.Address, UnixFileMode.None);

        await AssertFailsAsync("does not answer (Permission denied).");
    }

    [Fact]
    public async Task A_path_that_cannot_be_followed_may_still_belong_to_a_broker()
    {
        var folder = Path.GetDirectoryName(_world.Address)!;
        Directory.Delete(folder);
        File.WriteAllText(folder, "sample");

        await AssertFailsAsync("does not answer (The path cannot be followed).");
    }

    private async Task AssertNobodyAnswersAsync()
    {
        var (exitCode, output, error) = await RunAsync();

        Assert.Equal((ExitCodes.Success, ""), (exitCode, error));
        Assert.Equal($"No broker answers at {_world.Address}, so nothing was locked.", output);
    }

    private async Task AssertFailsAsync(string reason)
    {
        var (exitCode, output, error) = await RunAsync();

        Assert.Equal((ExitCodes.InternalError, ""), (exitCode, output));
        Assert.StartsWith($"tdkd-broker: Nothing was locked: what is at {_world.Address} {reason}", error);
        Assert.Contains("It is not tdkd-broker, or it is a broker of yours that hangs and still holds its keys.", error);
        Assert.EndsWith("pkill -KILL -u \"$USER\" -x tdkd-broker", error);
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(UserEnvironment? user = null)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await new RootCommand { LockCommand.Create(() => user ?? _world.User, Timeout) }.Parse(["lock"])
            .InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, TestContext.Current.CancellationToken);
        return (exitCode, output.ToString().Trim(), error.ToString().Trim());
    }
}
