using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

public sealed class BrokerLifecycleTests
{
    private const UnixFileMode OwnerOnlyFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode OwnerOnlyDirectory = OwnerOnlyFile | UnixFileMode.UserExecute;

    public BrokerLifecycleTests() => BrokerWorld.RequireSystem();

    [Fact]
    public async Task Unlock_serves_until_lock_and_leaves_nothing_behind()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, """{"answers":{},"usage":{"input_tokens":7}}""");
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor(upstream.Origin)));

        var forwarded = await broker.ForwardAsync();
        var locked = await broker.LockAsync();
        var exitCode = await broker.Run;

        Assert.Equal((200, null), (forwarded.Status, forwarded.Error));
        Assert.Equal($"Bearer {world.Key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
        Assert.Equal((204, BrokerProtocol.Version), (locked.Status, locked.Headers[BrokerProtocol.VersionHeader]));
        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.False(world.IsAddressTaken, "The address is still taken");
        Assert.Equal(
            ["started", "forward", "stopped"],
            world.AuditEntries.Select(entry => entry.GetProperty("event").GetString()));
        Assert.Equal("lock", world.AuditEntries[^1].GetProperty("error").GetString());
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task The_socket_and_its_directory_are_for_the_owner_only()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has no file modes; the access list of the pipe has its own test");
        await using var world = new BrokerWorld();
        await world.UnlockAsync(world.Vault(world.ProfileFor("http://127.0.0.1:9")));

        Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(world.Address));
        Assert.Equal(OwnerOnlyDirectory, File.GetUnixFileMode(Path.GetDirectoryName(world.Address)!));
        Assert.Equal(OwnerOnlyFile, File.GetUnixFileMode(world.AuditFile));
    }

    [Fact]
    public async Task Status_describes_the_unlocked_profiles_without_any_secret()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(
            world.ProfileFor("http://127.0.0.1:9", models: ["sample-1"], budget: new BudgetLimit(5, 100)),
            world.ProfileFor("http://127.0.0.1:9", name: "sample-work"));
        var broker = await world.UnlockAsync(vault, new UnlockOptions([BrokerWorld.Profile], false, []));

        var answer = await broker.SendAsync(new HttpRequestMessage(HttpMethod.Get, BrokerProtocol.StatusPath));
        var status = await broker.StatusAsync();

        var profile = Assert.Single(status.Profiles);
        var binding = Assert.Single(profile.Bindings);
        Assert.Equal((BrokerWorld.Profile, BrokerWorld.Endpoint), (profile.Name, profile.DefaultBinding));
        Assert.Equal(
            (BrokerWorld.Endpoint, BindingKind.Endpoint, "http://127.0.0.1:9", WireFormat.SystemOne, KeySourceKind.LocalVault),
            (binding.Name, binding.Kind, binding.Origin, binding.Format, binding.KeySource));
        Assert.Equal(["sample-1"], binding.AllowedModels);
        Assert.Equal((0, 5, 0, 100), (binding.Budget.RequestsUsed, binding.Budget.RequestsLimit, binding.Budget.InputTokensUsed, binding.Budget.InputTokensLimit));
        Assert.Equal(ProtectionLevel.L1, status.Protection);
        Assert.NotNull(status.ExpiresAt);
        Assert.False(world.Key.IsIn(answer.Everything));
        Assert.DoesNotContain("0000", answer.Body);
    }

    [Fact]
    public async Task The_keys_are_wiped_when_the_time_is_up()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));
        var broker = await world.UnlockAsync(
            world.Vault(world.ProfileFor(upstream.Origin)), adjust: environment => environment with { Clock = clock });

        Assert.Equal(clock.GetUtcNow() + UnlockEnvironment.DefaultLifetime, (await broker.StatusAsync()).ExpiresAt);
        clock.Advance(UnlockEnvironment.DefaultLifetime - TimeSpan.FromSeconds(1));
        Assert.Equal(200, (await broker.ForwardAsync()).Status);

        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(ExitCodes.Success, await broker.Run);
        Assert.False(world.IsAddressTaken);
        Assert.Equal("expired", world.AuditEntries[^1].GetProperty("error").GetString());
    }
}
