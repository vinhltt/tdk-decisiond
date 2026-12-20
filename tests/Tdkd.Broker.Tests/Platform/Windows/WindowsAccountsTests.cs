using System.Runtime.Versioning;
using System.Security.Principal;
using Tdkd.Broker.Platform.Windows;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Tests.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class WindowsAccountsTests
{
    public WindowsAccountsTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Asks Windows for accounts");

    [Fact]
    public void A_user_is_found_with_and_without_the_name_of_the_computer()
    {
        var name = WindowsAccounts.NameOf(BrokerPipe.OwnAccount);

        Assert.NotNull(name);
        Assert.Equal(BrokerPipe.OwnAccount, WindowsAccounts.FindUser(name));
        Assert.Equal(BrokerPipe.OwnAccount, WindowsAccounts.FindUser(Environment.UserName));
    }

    /// <summary>The service compares the account of a caller, so a group on its list would let nobody in.</summary>
    [Theory]
    [InlineData(WellKnownSidType.BuiltinAdministratorsSid)]
    [InlineData(WellKnownSidType.BuiltinUsersSid)]
    [InlineData(WellKnownSidType.WorldSid)]
    public void A_group_is_no_user(WellKnownSidType group)
    {
        var name = WindowsAccounts.NameOf(new SecurityIdentifier(group, null));

        Assert.NotNull(name);
        Assert.Null(WindowsAccounts.FindUser(name));
    }

    [Fact]
    public void An_unknown_name_or_account_is_no_error()
    {
        Assert.Null(WindowsAccounts.FindUser("sample-nobody"));
        Assert.Null(WindowsAccounts.NameOf(new SecurityIdentifier("S-1-5-21-1-2-3-4711")));
    }

    [Fact]
    public void Somebody_is_always_logged_on()
    {
        var user = WindowsAccounts.OfSession();

        Assert.NotNull(WindowsAccounts.NameOf(user));
    }
}
