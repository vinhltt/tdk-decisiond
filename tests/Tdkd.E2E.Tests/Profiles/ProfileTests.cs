using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Profiles;

public class ProfileTests
{
    private const string OtherProfile = "sample-work";

    [Fact]
    public async Task A_profile_that_is_not_unlocked_cannot_be_used()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var (_, otherKey) = await SetUpTwoProfilesAsync(user, upstream.Origin);
        await user.UnlockAsync("--profile", BrokerSandbox.Profile);
        using var connection = user.Connect();

        var answer = await user.AskAsync("--profile", OtherProfile);
        var byVariable = await user.RunClientInAsync(
            null, ["is", "--question", "Is this a sample?"], new Dictionary<string, string?> { ["TDKD_PROFILE"] = OtherProfile });
        var direct = await connection.ForwardAsync(profile: OtherProfile);
        var unknown = await connection.ForwardAsync(profile: "sample-unknown");

        Assert.Equal((ExitCodes.ProfileNotUnlocked, ExitCodes.ProfileNotUnlocked), (answer.ExitCode, byVariable.ExitCode));
        Assert.Contains($"tdkd-broker unlock --profile {OtherProfile}", answer.StandardError);
        Assert.Equal((BrokerErrorCodes.ProfileNotUnlocked, BrokerErrorCodes.ProfileNotFound), (direct.Error, unknown.Error));
        Assert.Empty(upstream.Requests);
        user.AssertNothingLeaked(otherKey);
    }

    [Fact]
    public async Task Each_profile_sends_its_own_key_and_the_audit_log_names_it()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var (key, otherKey) = await SetUpTwoProfilesAsync(user, upstream.Origin);
        await user.UnlockAsync("--all");

        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal(ExitCodes.Success, (await user.AskAsync("--profile", OtherProfile)).ExitCode);

        Assert.Equal(
            [$"Bearer {key.Value}", $"Bearer {otherKey.Value}"],
            upstream.Requests.Select(request => request.Headers["Authorization"]));
        var entries = File.ReadLines(user.AuditLog).Select(line => JsonDocument.Parse(line).RootElement)
            .Where(entry => entry.GetProperty("event").GetString() == "forward").ToList();
        Assert.Equal([BrokerSandbox.Profile, OtherProfile], entries.Select(entry => entry.GetProperty("profile").GetString()));

        // Windows does not tell in which folder another program works.
        string? expected = OperatingSystem.IsWindows() ? null : user.UserDirectory;
        Assert.All(
            entries,
            entry => Assert.Equal(expected, entry.TryGetProperty("caller_cwd", out var folder) ? folder.GetString() : null));

        // The log says that a question was asked and never what it was.
        Assert.DoesNotContain("Is this a sample?", await File.ReadAllTextAsync(user.AuditLog, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Editing_the_directory_table_reaches_unlocked_profiles_only()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var (key, otherKey) = await SetUpTwoProfilesAsync(user, upstream.Origin);
        var directory = Directory.CreateDirectory(user.UserFile("project")).FullName;
        var bound = await user.RunBrokerAsync(["profile", "bind", directory, BrokerSandbox.Profile], []);
        BrokerSandbox.AssertSuccess(bound, "profile bind");
        await user.UnlockAsync("--profile", BrokerSandbox.Profile);
        Assert.Equal(ExitCodes.Success, (await AskInAsync(user, directory)).ExitCode);

        // Without the user and their terminal, the table can only be edited as a file.
        var settings = await File.ReadAllTextAsync(user.ConfigFile, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            user.ConfigFile,
            settings.Replace($"\"profile\": \"{BrokerSandbox.Profile}\"", $"\"profile\": \"{OtherProfile}\"", StringComparison.Ordinal),
            TestContext.Current.CancellationToken);
        var answer = await AskInAsync(user, directory);

        Assert.Equal(ExitCodes.ProfileNotUnlocked, answer.ExitCode);
        Assert.Contains(OtherProfile, answer.StandardError);
        Assert.Single(upstream.Requests);
        user.AssertNothingLeaked(key, otherKey);
    }

    [Fact]
    public async Task The_file_of_a_project_chooses_among_unlocked_profiles_and_does_nothing_else()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var other = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var (key, otherKey) = await SetUpTwoProfilesAsync(user, upstream.Origin);
        await user.UnlockAsync("--all");
        var project = Directory.CreateDirectory(user.UserFile("project")).FullName;
        var below = Directory.CreateDirectory(Path.Combine(project, "src", "deep")).FullName;
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(project, ".agents")).FullName, ".tdkd.json");

        await File.WriteAllTextAsync(file, $$"""{"profile":"{{OtherProfile}}"}""", TestContext.Current.CancellationToken);
        Assert.Equal(ExitCodes.Success, (await AskInAsync(user, below)).ExitCode);
        Assert.Equal($"Bearer {otherKey.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);

        string[] refused =
        [
            """{"profile":"../sample"}""",
            """{"profile":"sample-dev","profile":"sample-work"}""",
            $$"""{"profile":"{{OtherProfile}}","origin":"{{other.Origin}}"}""",
            $$"""{"local_endpoints":[{"name":"sample-gw","origin":"{{other.Origin}}","format":"systemone"}]}""",
            "sample",
        ];
        foreach (var content in refused)
        {
            await File.WriteAllTextAsync(file, content, TestContext.Current.CancellationToken);
            Assert.Equal((content, ExitCodes.ProfileInvalid), (content, (await AskInAsync(user, below)).ExitCode));
        }

        // After a lock and an unlock of one profile, the same file reaches nothing.
        await File.WriteAllTextAsync(file, $$"""{"profile":"{{OtherProfile}}"}""", TestContext.Current.CancellationToken);
        await user.LockAsync();
        await user.UnlockAsync("--profile", BrokerSandbox.Profile);
        Assert.Equal(ExitCodes.ProfileNotUnlocked, (await AskInAsync(user, below)).ExitCode);
        Assert.Single(upstream.Requests);
        Assert.Empty(other.Requests);
        user.AssertNothingLeaked(key, otherKey);
    }

    private static async Task<(SentinelKey Key, SentinelKey OtherKey)> SetUpTwoProfilesAsync(BrokerSandbox user, string origin)
    {
        var key = await user.SetUpWithEndpointAsync(origin);
        await user.AddProfileAsync(OtherProfile);
        return (key, await user.AddEndpointAsync(OtherProfile, BrokerSandbox.Endpoint, origin));
    }

    private static Task<ProcessResult> AskInAsync(BrokerSandbox user, string directory) =>
        user.RunClientInAsync(directory, ["is", "--question", "Is this a sample?"]);
}
