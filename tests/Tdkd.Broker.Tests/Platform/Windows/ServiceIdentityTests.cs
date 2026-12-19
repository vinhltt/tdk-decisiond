using System.ComponentModel;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Windows;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform.Windows;

[SupportedOSPlatform("windows")]
public sealed class ServiceIdentityTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public ServiceIdentityTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has this encryption");

    private string Stored => _directory.PathOf("identity");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void The_stored_form_hides_the_identity_and_gives_it_back()
    {
        var identity = SentinelKey.Create();

        var encrypted = ServiceIdentity.Wrap(identity.Bytes);
        File.WriteAllBytes(Stored, encrypted);

        Assert.False(identity.IsIn(encrypted), "The identity is stored as it is");
        Assert.Equal(identity.Value, Encoding.ASCII.GetString(ServiceIdentity.Read(Stored)));
    }

    [Fact]
    public void A_changed_identity_is_refused_with_what_to_do()
    {
        var encrypted = ServiceIdentity.Wrap("sample"u8);
        encrypted[^10] ^= 1;
        File.WriteAllBytes(Stored, encrypted);

        Assert.Throws<Win32Exception>(() => MachineEncryption.Decrypt(encrypted));
        var refused = Assert.Throws<CommandException>(() => ServiceIdentity.Read(Stored));

        Assert.Equal(ExitCodes.InternalError, refused.ExitCode);
        Assert.Contains("cannot decrypt the identity", refused.Message);
        Assert.Contains("service uninstall", refused.Message);
    }

    [Fact]
    public void A_missing_identity_is_an_error_of_its_own()
    {
        var refused = Assert.Throws<CommandException>(() => ServiceIdentity.Read(Stored));

        Assert.Contains("is missing", refused.Message);
    }
}
