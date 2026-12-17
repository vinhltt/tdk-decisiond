using Tdkd.Contracts.Upstream;
using Tdkd.E2E.Tests.Support;

namespace Tdkd.E2E.Tests.Live;

/// <summary>
/// Calls the real providers. Each one runs only when its key is there, and skips itself otherwise. See <see cref="LiveKey"/>.
/// </summary>
public class LiveProviderTests
{
    public static TheoryData<string> Providers { get; } = [.. ProviderNames.All];

    [Theory]
    [MemberData(nameof(Providers))]
    public async Task A_real_provider_gives_a_typed_answer_to_every_kind_of_question(string provider)
    {
        var key = LiveKey.Require(provider);
        await using var user = new BrokerSandbox();
        await user.SetUpAsync();
        await user.AddProfileAsync(BrokerSandbox.Profile);
        await user.RunVaultCommandAsync(
            ["key", "add", "--profile", BrokerSandbox.Profile, "--provider", provider], key.Steps);

        await SampleQuestions.AskAsync(user, provider, () => key.AssertNotLeakedBy(user));
    }
}
