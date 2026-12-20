using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Tests;

public class BrokerGuidanceTests
{
    private const string AsAdministrator = "a PowerShell that was started with \"Run as administrator\"";

    [Theory]
    [InlineData(OsFamily.Linux)]
    [InlineData(OsFamily.MacOS)]
    [InlineData(OsFamily.Windows)]
    public void A_broker_of_the_user_takes_a_change_over_with_an_unlock(OsFamily os)
    {
        var guidance = new BrokerGuidance(ProtectionLevel.L1, os);

        Assert.Equal(
            "not unlocked. Ask the user to run 'tdkd-broker unlock --profile sample-dev' in their own terminal",
            guidance.MissingProfile("sample-dev"));
        Assert.Equal(
            "Stop sending requests and tell the user; only the user can raise the limit, by running "
            + "'tdkd-broker budget set --profile sample-dev --provider openrouter' in their own terminal, "
            + "with a new --requests-per-day or --input-tokens-per-day, and then 'tdkd-broker unlock'",
            guidance.StopOnBudget("sample-dev", "openrouter"));
        Assert.All(All(guidance), text => Assert.DoesNotContain("--service", text));
        Assert.All(All(guidance), text => Assert.DoesNotContain("sudo", text));
    }

    [Theory]
    [InlineData(OsFamily.Linux, "sudo tdkd-broker", "their own terminal")]
    [InlineData(OsFamily.MacOS, "sudo /opt/tdkd/bin/tdkd-broker", "their own terminal")]
    [InlineData(OsFamily.Windows, "\\tdkd\\tdkd-broker.exe\"", AsAdministrator)]
    public void The_service_is_changed_by_an_administrator(OsFamily os, string program, string terminal)
    {
        var guidance = new BrokerGuidance(ProtectionLevel.L2, os);

        var profile = guidance.MissingProfile("sample-dev");
        var budget = guidance.StopOnBudget("sample-dev", "openrouter");

        Assert.StartsWith("not in the vault of the broker service. Ask the user to check the name, or to add the profile with '", profile);
        Assert.EndsWith($"{program} provision --profile sample-dev --provider <provider>' in {terminal}", profile);
        Assert.Contains($"{program} budget set --profile sample-dev --provider openrouter --service' in {terminal}", budget);
        Assert.Contains($"{program} provision --profile sample-dev --provider <provider>' in {terminal}", guidance.AddKey("sample-dev"));
        Assert.Contains($"{program} update' in {terminal}", guidance.InstallSameVersion());
    }

    /// <summary>It unlocks itself. An unlock by the user starts another broker, which the client would not even ask.</summary>
    [Theory]
    [InlineData(OsFamily.Linux)]
    [InlineData(OsFamily.MacOS)]
    [InlineData(OsFamily.Windows)]
    public void Nobody_is_asked_to_unlock_the_service(OsFamily os) =>
        Assert.All(All(new BrokerGuidance(ProtectionLevel.L2, os)), text => Assert.DoesNotContain("unlock", text));

    private static string[] All(BrokerGuidance guidance) =>
    [
        guidance.MissingProfile("sample-dev"),
        guidance.AddKey("sample-dev"),
        guidance.StopOnBudget("sample-dev", "openrouter"),
        guidance.InstallSameVersion(),
        guidance.Update(),
    ];
}
