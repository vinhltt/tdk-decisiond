using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Tests.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>The program after <c>unlock</c>, with the world's vault, until <see cref="LockAsync"/>.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class RunningProgram
{
    private readonly CommandWorld _world;
    private readonly Task<(int ExitCode, string Output)> _unlock;

    private RunningProgram(CommandWorld world, Task<(int ExitCode, string Output)> unlock)
    {
        _world = world;
        _unlock = unlock;
    }

    /// <summary>Unlocks at a terminal and returns once the broker answers.</summary>
    /// <remarks>
    /// The published program returns as soon as the daemon serves. The one from the build tree has no launcher and stays in
    /// the foreground until it is locked, so nobody may wait for it here.
    /// </remarks>
    public static async Task<RunningProgram> UnlockAsync(CommandWorld world)
    {
        var unlock = world.RunInTerminalAsync(redirect: false, [world.TypePassphrase()], "unlock");
        for (var attempt = 0; attempt < 600 && !File.Exists(world.SocketPath); attempt++)
        {
            if (unlock.IsCompleted && !File.Exists(world.SocketPath))
            {
                Assert.Fail($"Unlock ended without a broker:\n{(await unlock).Output}");
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        return new RunningProgram(world, unlock);
    }

    /// <summary>Sends one request to the endpoint and returns the status of the answer.</summary>
    public async Task<int> ForwardAsync(string endpoint)
    {
        using var client = BrokerSocketClient.Create(_world.SocketPath);

        // The socket file exists a moment before the broker listens on it.
        for (var attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.ForwardPath)
            {
                Content = new StringContent("""{"model":"sample-1"}""", Encoding.UTF8, "application/json"),
                Headers =
                {
                    { BrokerProtocol.VersionHeader, BrokerProtocol.Version },
                    { BrokerProtocol.ProfileHeader, CommandWorld.Profile },
                    { BrokerProtocol.BindingHeader, endpoint },
                    { BrokerProtocol.UpstreamMethodHeader, "POST" },
                    { BrokerProtocol.UpstreamPathHeader, "/v1/systemone" },
                },
            };
            try
            {
                using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
                return (int)response.StatusCode;
            }
            catch (HttpRequestException) when (attempt < 100)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }
    }

    /// <summary>Locks without a terminal, waits for the end of unlock, and returns what unlock showed.</summary>
    public async Task<string> LockAsync()
    {
        var locked = await _world.RunWithoutTerminalAsync("lock");
        Assert.Equal((ExitCodes.Success, ""), (locked.ExitCode, locked.StandardError));
        var (exitCode, screen) = await _unlock;
        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.False(File.Exists(_world.SocketPath), "The socket is still there");
        return screen;
    }
}
