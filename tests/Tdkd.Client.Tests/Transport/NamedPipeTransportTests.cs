using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;

namespace Tdkd.Client.Tests.Transport;

[SupportedOSPlatform("windows")]
public sealed class NamedPipeTransportTests
{
    /// <summary>Without a buffer, whoever writes waits until the other side reads.</summary>
    private const int BufferSize = 4096;

    private readonly string _name = $"tdkd-test-{Guid.NewGuid():N}";

    public NamedPipeTransportTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows pipes only");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static SecurityIdentifier CurrentUser
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!;
        }
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_pipe_that_the_service_does_not_own()
    {
        // What a program of the user does before the service starts: it takes the name for itself.
        await using var pipe = CreatePipe(CurrentUser);
        var received = CountBytesAsync(pipe);

        var refusal = await Assert.ThrowsAsync<ClientException>(() => ConnectAsync(ProtectionLevel.L2));

        Assert.Equal(ExitCodes.BrokerLocked, refusal.ExitCode);
        Assert.Contains("is not served by the service tdkd-broker", refusal.Message);
        Assert.Contains("Nothing was sent", refusal.Message);
        Assert.Equal(0, await received);
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_pipe_of_another_account()
    {
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "Only an administrator can give a pipe to another account");
        await using var pipe = CreatePipe(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        var received = CountBytesAsync(pipe);

        var refusal = await Assert.ThrowsAsync<ClientException>(() => ConnectAsync(ProtectionLevel.L1));

        Assert.Contains("is not served by your own user", refusal.Message);
        Assert.Equal(0, await received);
    }

    [Fact]
    public async Task The_pipe_of_this_user_learns_who_asks_and_cannot_act_in_that_name()
    {
        await using var pipe = CreatePipe(CurrentUser);
        var connected = pipe.WaitForConnectionAsync(Cancellation);

        var result = await ConnectAsync(ProtectionLevel.L1);
        await connected;
        await using var stream = Assert.IsAssignableFrom<Stream>(result.Stream);
        await stream.WriteAsync("ask"u8.ToArray(), Cancellation);
        await pipe.ReadExactlyAsync(new byte[3], Cancellation);
        (SecurityIdentifier? User, TokenImpersonationLevel Level) client = default;
        pipe.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
            client = (identity.User, identity.ImpersonationLevel);
        });

        Assert.Equal((CurrentUser, TokenImpersonationLevel.Identification), client);
        await pipe.WriteAsync("answer"u8.ToArray(), Cancellation);
        var answer = new byte[6];
        await stream.ReadExactlyAsync(answer, Cancellation);
        Assert.Equal("answer"u8.ToArray(), answer);
    }

    /// <summary>With the right to create an instance, a stranger could answer on a pipe that the service owns.</summary>
    [Fact]
    public async Task The_right_to_read_and_write_is_enough()
    {
        await using var pipe = CreatePipe(CurrentUser, PipeAccessRights.ReadWrite);
        var connected = pipe.WaitForConnectionAsync(Cancellation);

        var result = await ConnectAsync(ProtectionLevel.L1);
        await connected;

        await Assert.IsAssignableFrom<Stream>(result.Stream).DisposeAsync();
    }

    [Fact]
    public async Task A_missing_pipe_is_no_problem_and_takes_no_time()
    {
        var started = System.Diagnostics.Stopwatch.StartNew();

        var result = await ConnectAsync(ProtectionLevel.L1);

        Assert.Equal(ConnectResult.NothingListens, result);
        Assert.True(started.Elapsed < TimeSpan.FromSeconds(1), $"It took {started.Elapsed}");
    }

    [Fact]
    public async Task A_pipe_that_excludes_this_user_is_named()
    {
        await using var pipe = CreatePipe(CurrentUser, rights: null);

        var result = await ConnectAsync(ProtectionLevel.L1);

        Assert.Null(result.Stream);
        Assert.Equal($"this user may not use the pipe {_name}", result.Problem);
        Assert.True(result.IsClosedToUser);
    }

    [Fact]
    public async Task A_busy_pipe_is_waited_for_and_then_given_up_on()
    {
        await using var pipe = CreatePipe(CurrentUser);
        var connected = pipe.WaitForConnectionAsync(Cancellation);
        var first = await ConnectAsync(ProtectionLevel.L1);
        await connected;

        var second = await ConnectAsync(ProtectionLevel.L1);

        Assert.Equal($"the pipe {_name} accepts no more clients", second.Problem);
        await first.Stream!.DisposeAsync();
    }

    [Fact]
    public async Task The_account_of_the_service_is_the_one_that_Windows_computes()
    {
        var shown = await ProcessRunner.RunAsync("sc.exe", ["showsid", BrokerAddress.WindowsServiceName]);

        Assert.Contains(
            BrokerPipe.AccountOfService(BrokerAddress.WindowsServiceName).Value, shown.StandardOutput);
    }

    private Task<ConnectResult> ConnectAsync(ProtectionLevel level) =>
        NamedPipeTransport.ForThisUser().ConnectAsync(new BrokerAddress(level, BrokerTransport.NamedPipe, _name), Cancellation);

    /// <param name="rights">What the user may do with the pipe; null for nothing.</param>
    private NamedPipeServerStream CreatePipe(
        SecurityIdentifier owner, PipeAccessRights? rights = PipeAccessRights.FullControl)
    {
        var security = new PipeSecurity();
        security.SetOwner(owner);
        security.AddAccessRule(rights is { } granted
            ? new PipeAccessRule(CurrentUser, granted, AccessControlType.Allow)
            : new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            _name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, BufferSize, BufferSize, security);
    }

    private static async Task<int> CountBytesAsync(NamedPipeServerStream pipe)
    {
        await pipe.WaitForConnectionAsync(Cancellation);
        var buffer = new byte[4096];
        var total = 0;
        while (await pipe.ReadAsync(buffer, Cancellation) is var count and > 0)
        {
            total += count;
        }

        return total;
    }
}
