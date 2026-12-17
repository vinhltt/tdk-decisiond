using Tdkd.Broker.Hardening;
using Tdkd.Broker.KeySources;
using Tdkd.Broker.Terminal;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Vault;

namespace Tdkd.Broker.Tests;

public class BrokerFailureTests
{
    public static TheoryData<Exception, int> Known => new()
    {
        { new NoTerminalException(), ExitCodes.NoTerminal },
        { new ReleaseVerificationException("sample"), ExitCodes.SignatureInvalid },
        { new VaultException(VaultError.RolledBack, "sample"), ExitCodes.VaultRollback },
        { new VaultException(VaultError.WrongUnlockSecret, "sample"), ExitCodes.WrongUnlockSecret },
        { new VaultException(VaultError.NotFound, "sample"), ExitCodes.InvalidUsage },
        { new VaultException(VaultError.Corrupted, "sample"), ExitCodes.InternalError },
        { new KeySourceException("sample"), ExitCodes.KeySourceRejected },
        { new UnsafeEnvironmentException("sample"), ExitCodes.UnsafeEnvironment },
        { new SecretTooLongException(10), ExitCodes.InvalidUsage },
        { new OperationCanceledException(), ExitCodes.InvalidUsage },
    };

    [Theory]
    [MemberData(nameof(Known), DisableDiscoveryEnumeration = true)]
    public void Known_failures_have_their_own_exit_code(Exception exception, int exitCode)
    {
        Assert.Equal(exitCode, BrokerFailure.Describe(exception).ExitCode);
    }

    [Fact]
    public void An_unexpected_failure_shows_its_type_but_not_its_message()
    {
        var (exitCode, message) = BrokerFailure.Describe(new InvalidOperationException("sample detail"));

        Assert.Equal(ExitCodes.InternalError, exitCode);
        Assert.Contains(nameof(InvalidOperationException), message);
        Assert.DoesNotContain("sample detail", message);
    }
}
