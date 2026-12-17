using Tdkd.Contracts;
using Tdkd.TestSupport.Pty;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Commands;

/// <summary><c>model</c> and <c>budget</c>.</summary>
public sealed class LimitCommandTests : IDisposable
{
    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task The_list_of_models_grows_shrinks_and_never_opens_again_by_itself()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));

        var open = await RunAsync("model", "list");
        var early = await ForProviderAsync("model", "rm", "sample-1");
        var two = await ForProviderAsync("model", "allow", "sample-1", "@sample/model-2");
        var same = await ForProviderAsync("model", "allow", "sample-1");
        var limited = await RunAsync("model", "list", "--profile", "sample-dev");
        var unknown = await ForProviderAsync("model", "rm", "sample-1", "Sample-1");
        var one = await ForProviderAsync("model", "rm", "sample-1");
        var none = await ForProviderAsync("model", "rm", "@sample/model-2");
        var closed = await RunAsync("model", "list");

        Assert.EndsWith("openrouter  any", open.Output.Trim());
        Assert.Contains("has no list of models, so it allows all", early.Error);
        Assert.Contains("now allows only: sample-1, @sample/model-2", two.Output);
        Assert.Contains("now allows only: sample-1, @sample/model-2", same.Output);
        Assert.EndsWith("openrouter  sample-1, @sample/model-2", limited.Output.Trim());
        Assert.Equal(ExitCodes.InvalidUsage, unknown.ExitCode);
        Assert.Contains("It has: sample-1, @sample/model-2", unknown.Error);
        Assert.Contains("now allows only: @sample/model-2", one.Output);
        Assert.Contains("now allows no model, so it refuses every request", none.Output);
        Assert.EndsWith("openrouter  none", closed.Output.Trim());
        Assert.Empty(_world.Read(payload => payload.Profiles[0].Bindings[0].AllowedModels)!);
    }

    [Fact]
    public async Task The_list_of_models_is_dropped_only_on_request()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        await ForProviderAsync("model", "allow", "sample-1");

        var reopened = await ForProviderAsync("model", "allow", "--any");

        Assert.Contains("openrouter in profile sample-dev now allows every model", reopened.Output);
        Assert.Null(_world.Read(payload => payload.Profiles[0].Bindings[0].AllowedModels));
    }

    [Theory]
    [InlineData]
    [InlineData("sample-1", "--any")]
    public async Task Allowing_models_takes_either_names_or_all_of_them(params string[] arguments)
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));

        var result = await _world.RunAsync(
            new UserAtTerminal(), ["model", "allow", .. arguments, "--profile", "sample-dev", "--provider", "openrouter"]);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("or use --any to allow all of them, but not both", result.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sample 1")]
    [InlineData("sämple")]
    [InlineData("sample\n1")]
    public async Task A_model_id_must_be_plain_text(string model)
    {
        var result = await _world.RunAsync(
            new UserAtTerminal(), "model", "allow", "--profile", "sample-dev", "--provider", "openrouter", "--", model);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("A model id has", result.Error);
    }

    [Fact]
    public async Task Each_limit_changes_only_when_it_is_named()
    {
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));

        var requests = await ForProviderAsync("budget", "set", "--requests-per-day", "10");
        var afterRequests = Budget();
        var tokens = await ForProviderAsync("budget", "set", "--input-tokens-per-day", "0");
        var afterTokens = Budget();
        var removed = await ForProviderAsync("budget", "set", "--requests-per-day", "none");

        Assert.Contains("10 requests and any number of input tokens", requests.Output);
        Assert.Contains("10 requests and 0 input tokens", tokens.Output);
        Assert.Contains("any number of requests and 0 input tokens", removed.Output);
        Assert.Equal(new BudgetLimit(10, null), afterRequests);
        Assert.Equal(new BudgetLimit(10, 0), afterTokens);
        Assert.Equal(new BudgetLimit(null, 0), Budget());

        BudgetLimit Budget() => _world.Read(payload => payload.Profiles[0].Bindings[0].Budget);
    }

    [Theory]
    [InlineData]
    [InlineData("--requests-per-day", "-1")]
    [InlineData("--requests-per-day", "1.5")]
    [InlineData("--requests-per-day", "")]
    [InlineData("--input-tokens-per-day", "99999999999999999999")]
    public async Task A_limit_must_be_a_whole_number_or_none(params string[] options)
    {
        var result = await _world.RunAsync(
            new UserAtTerminal(), ["budget", "set", "--profile", "sample-dev", "--provider", "openrouter", .. options]);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_command_for_limits_works_in_a_terminal(bool redirect)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");
        _world.WithProfile(CommandWorld.Provider("openrouter", _world.NewSecret()));
        string[] target = ["--profile", "sample-dev", "--provider", "openrouter"];

        (string[] Args, string Expected)[] commands =
        [
            (["model", "allow", "sample-1", .. target], "now allows only: sample-1"),
            (["model", "list"], "openrouter  sample-1"),
            (["model", "rm", "sample-1", .. target], "now allows no model"),
            (["budget", "set", "--requests-per-day", "10", .. target], "10 requests"),
        ];
        foreach (var (args, expected) in commands)
        {
            var (exitCode, output) = await _world.RunInTerminalAsync(redirect, [_world.TypePassphrase()], args);

            Assert.True(exitCode == ExitCodes.Success, $"{string.Join(' ', args)} ended with {exitCode}:\n{output}");
            Assert.Contains(expected, output);
        }
    }

    private Task<CommandResult> RunAsync(params string[] args) => _world.RunAsync(_world.UserWithPassphrase, args);

    private Task<CommandResult> ForProviderAsync(params string[] args) =>
        RunAsync([.. args, "--profile", CommandWorld.Profile, "--provider", "openrouter"]);
}
