using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Tests.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>What a new user does, from an empty home directory to the first answered request, with the program itself.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class FirstUseTests
{
    private const string Endpoint = "sample-gw";
    private const string Path = "/v1/systemone";

    [Fact]
    public async Task From_setup_to_lock_the_upstream_gets_the_key_and_nothing_else_shows_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The broker serves only on Linux yet");
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, """{"answers":{},"usage":{"input_tokens":7}}""");
        using var world = new CommandWorld();
        var key = world.NewSecret();

        await RequireSuccessAsync(
            world,
            [
                PtyStep.TypeText("Generate a strong passphrase", "n\n"), world.TypeSecret("New passphrase: ", world.Passphrase),
                world.TypeSecret("Type it again: ", world.Passphrase), PtyStep.TypeText("Create a recovery key?", "n\n"),
            ],
            "setup");
        await RequireSuccessAsync(world, [world.TypePassphrase()], "profile", "add", CommandWorld.Profile);

        // A built-in provider has a fixed address on the internet, so the upstream of this test is a declared endpoint.
        await RequireSuccessAsync(
            world,
            [world.TypePassphrase(), PtyStep.TypeText("Enter for none", "\n")],
            "endpoint", "add", Endpoint, "--profile", CommandWorld.Profile, "--origin", upstream.Origin,
            "--format", "systemone", "--auth-header", "Authorization");
        await RequireSuccessAsync(
            world,
            [world.TypePassphrase(), world.TypeSecret($"Key for {Endpoint}", key)],
            "key", "add", "--profile", CommandWorld.Profile, "--provider", Endpoint);

        // The published program returns once the daemon serves; the one from the build tree stays until lock.
        var unlocked = world.RunInTerminalAsync(redirect: false, [world.TypePassphrase()], "unlock");
        await WaitForSocketAsync(world.SocketPath, unlocked);
        var status = await ForwardAsync(world.SocketPath);
        var locked = await world.RunWithoutTerminalAsync("lock");

        Assert.Equal(200, status);
        var request = Assert.Single(upstream.Requests);
        Assert.Equal($"Bearer {key.Value}", request.Headers["Authorization"]);
        Assert.Equal((ExitCodes.Success, ""), (locked.ExitCode, locked.StandardError));
        var (exitCode, screen) = await unlocked;
        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains($"{Endpoint}  {upstream.Origin}  key from the vault", screen);
        Assert.False(File.Exists(world.SocketPath));
        RequireNoSecretInFiles(world);
    }

    private static async Task RequireSuccessAsync(CommandWorld world, PtyStep[] steps, params string[] args)
    {
        var (exitCode, output) = await world.RunInTerminalAsync(redirect: false, steps, args);
        Assert.True(exitCode == ExitCodes.Success, $"{args[0]} ended with {exitCode}:\n{output}");
    }

    private static async Task WaitForSocketAsync(string path, Task<(int ExitCode, string Output)> unlock)
    {
        for (var attempt = 0; attempt < 600 && !File.Exists(path); attempt++)
        {
            Assert.False(unlock.IsCompleted && !File.Exists(path), "Unlock ended without a broker");
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.True(File.Exists(path), "The broker did not start");
    }

    private static async Task<int> ForwardAsync(string socketPath)
    {
        using var client = BrokerSocketClient.Create(socketPath);
        using var request = new HttpRequestMessage(HttpMethod.Post, BrokerProtocol.ForwardPath)
        {
            Content = new StringContent("""{"model":"sample-1"}""", Encoding.UTF8, "application/json"),
            Headers =
            {
                { BrokerProtocol.VersionHeader, BrokerProtocol.Version },
                { BrokerProtocol.ProfileHeader, CommandWorld.Profile },
                { BrokerProtocol.BindingHeader, Endpoint },
                { BrokerProtocol.UpstreamMethodHeader, "POST" },
                { BrokerProtocol.UpstreamPathHeader, Path },
            },
        };

        // The socket file exists a moment before the broker listens on it.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await client.SendAsync(Copy(request), TestContext.Current.CancellationToken);
                return (int)response.StatusCode;
            }
            catch (HttpRequestException) when (attempt < 100)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }
        }
    }

    /// <summary>A request can be sent only once.</summary>
    private static HttpRequestMessage Copy(HttpRequestMessage request)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Content = request.Content };
        foreach (var (name, values) in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(name, values);
        }

        return copy;
    }

    private static void RequireNoSecretInFiles(CommandWorld world)
    {
        string[] folders =
        [
            System.IO.Path.GetDirectoryName(world.Paths.ConfigFile)!, world.Paths.DataDirectory, world.Paths.StateDirectory,
        ];
        foreach (var file in folders.SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)))
        {
            world.RequireNoSecret(Encoding.Latin1.GetString(File.ReadAllBytes(file)));
        }
    }
}
