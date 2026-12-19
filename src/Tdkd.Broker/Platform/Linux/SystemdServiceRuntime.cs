using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Platform.Linux;

/// <summary>The broker while systemd runs it.</summary>
[SupportedOSPlatform("linux")]
internal sealed class SystemdServiceRuntime() : UnixServiceRuntime(OsFamily.Linux, "systemd")
{
    public override IIdentitySource Identity => new ServiceIdentitySource(ReadIdentity);

    /// <summary>systemd ends the service with a signal, so there is no call to wait for.</summary>
    public override void ReportServing(Action stop) => SystemdNotification.Ready();

    protected override UnixAccount? FindServiceAccount() => LinuxAccounts.Read().Find(BrokerAddress.ServiceAccount);

    protected override bool TryAdmit(string socketPath, IEnumerable<uint> users) =>
        SocketAccessList.TryAdmit(socketPath, users);

    private byte[] ReadIdentity()
    {
        var plain = Path.Combine(Paths.DataDirectory, ServiceIdentitySource.PlainFile);
        try
        {
            return SecretFile.Read(File.Exists(SystemdUnit.CredentialPath) ? SystemdUnit.CredentialPath : plain);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(
                $"The identity that opens the vault is neither at {SystemdUnit.CredentialPath} nor at {plain}",
                ExitCodes.UnsafeEnvironment);
        }
    }
}
