using System.Text;
using Tdkd.Broker.Tests.Daemon;
using Tdkd.Contracts;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>What a new user does, from an empty home directory to the first answered request, with the program itself.</summary>
[Collection(UsesOwnPipe.Name)]
public sealed class FirstUseTests
{
    private const string Endpoint = "sample-gw";

    public FirstUseTests() => BrokerWorld.RequireSystem();

    [Fact]
    public async Task From_setup_to_lock_the_upstream_gets_the_key_and_nothing_else_shows_it()
    {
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
            [
                world.TypePassphrase(), PtyStep.TypeText("Use the key over http all the same? [y/N] ", "y\n"),
                world.TypeSecret($"Key for {Endpoint}", key),
            ],
            "key", "add", "--profile", CommandWorld.Profile, "--provider", Endpoint);

        var broker = await RunningProgram.UnlockAsync(world);
        var status = await broker.ForwardAsync(Endpoint);
        var screen = await broker.LockAsync();

        Assert.Equal(200, status);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        Assert.Contains($"{Endpoint}  {upstream.Origin}  key from the vault", screen);
        RequireNoSecretInFiles(world);
    }

    [Fact]
    public async Task A_change_while_the_broker_runs_counts_only_after_the_next_unlock()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        using var world = new CommandWorld();
        var (first, second) = (world.NewSecret(), world.NewSecret());
        world.WithProfile(CommandWorld.Endpoint(Endpoint, first, upstream.Origin));

        var broker = await RunningProgram.UnlockAsync(world);
        await broker.ForwardAsync(Endpoint);
        var changed = await world.RunAsync(
            world.UserWithPassphrase.Answers("Replace it?", "y").Answers("over http all the same?", "y")
                .Types($"Key for {Endpoint}", second),
            "key", "add", "--profile", CommandWorld.Profile, "--provider", Endpoint);
        var listed = await world.RunAsync(world.UserWithPassphrase, "key", "list");
        await broker.ForwardAsync(Endpoint);
        await broker.LockAsync();
        broker = await RunningProgram.UnlockAsync(world);
        await broker.ForwardAsync(Endpoint);
        await broker.LockAsync();

        Assert.Contains("The running broker still uses the old settings", changed.Output);
        Assert.DoesNotContain("running broker", listed.Output);
        Assert.Equal(
            [$"Bearer {first.Value}", $"Bearer {first.Value}", $"Bearer {second.Value}"],
            upstream.Requests.Select(request => request.Headers["Authorization"]));
    }

    private static async Task RequireSuccessAsync(CommandWorld world, PtyStep[] steps, params string[] args)
    {
        var (exitCode, output) = await world.RunInTerminalAsync(redirect: false, steps, args);
        Assert.True(exitCode == ExitCodes.Success, $"{args[0]} ended with {exitCode}:\n{output}");
    }

    private static void RequireNoSecretInFiles(CommandWorld world)
    {
        string[] folders =
        [
            Path.GetDirectoryName(world.Paths.ConfigFile)!, world.Paths.DataDirectory, world.Paths.StateDirectory,
        ];
        foreach (var file in folders.SelectMany(folder => Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)))
        {
            world.RequireNoSecret(Encoding.Latin1.GetString(File.ReadAllBytes(file)));
        }
    }
}
