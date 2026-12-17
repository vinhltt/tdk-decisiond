using System.Runtime.Versioning;
using System.Security.AccessControl;
using Tdkd.Broker.Hardening.Windows;

namespace Tdkd.Broker.Tests.Hardening.Windows;

[SupportedOSPlatform("windows")]
public class AccessListTests
{
    private const int Harmless = 0x101001;

    public AccessListTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows access lists only");

    [Theory]
    [InlineData("D:P(A;;GA;;;SY)(A;;0x101001;;;OW)", true)]
    [InlineData("D:P(A;;0x101001;;;OW)", true)]
    [InlineData("D:P(A;;0x100000;;;OW)", true)]
    [InlineData("D:P(A;;GA;;;SY)(D;;GA;;;WD)(A;;0x101001;;;OW)", true)]
    [InlineData("D:P(A;;0x101011;;;OW)", false)] // may also read the memory
    [InlineData("D:P(A;;0x101001;;;OW)(A;;0x1000;;;BA)", false)] // somebody else is listed
    [InlineData("D:P(A;;GA;;;SY)", false)] // the owner keeps the right to rewrite the list
    [InlineData("D:P", false)]
    [InlineData("O:SY", false)] // no list at all, which means everybody
    public void Only_a_list_that_limits_the_owner_and_names_nobody_else_counts(string descriptor, bool expected)
    {
        Assert.Equal(expected, AccessList.GrantsOnly(new RawSecurityDescriptor(descriptor).DiscretionaryAcl, Harmless));
    }

    [Fact]
    public void The_lists_for_the_broker_pass_their_own_check()
    {
        Assert.True(AccessList.GrantsOnly(new RawSecurityDescriptor(AccessList.ForProcess, 0).DiscretionaryAcl, Harmless));
        Assert.True(AccessList.GrantsOnly(new RawSecurityDescriptor(AccessList.ForThread, 0).DiscretionaryAcl, 0x100000));
    }

    [Fact]
    public void A_process_that_nobody_protected_is_recognized()
    {
        Assert.False(AccessList.ProtectsThisProcess());
        Assert.False(AccessList.ProtectsThisToken());
    }
}
