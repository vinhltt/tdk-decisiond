using System.Globalization;
using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.Terminal;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Platform.Linux;

/// <summary>The broker while systemd runs it.</summary>
[SupportedOSPlatform("linux")]
internal sealed class SystemdServiceRuntime : IServiceRuntime
{
    public ServicePaths Paths { get; } = ServicePaths.For(OsFamily.Linux);

    public IIdentitySource Identity => new ServiceIdentitySource(ReadIdentity);

    /// <summary>
    /// Nothing is secret about the command itself. The check keeps a person from starting a second broker by hand that
    /// looks like the service but has none of the limits in its unit.
    /// </summary>
    public void RequireServiceProcess()
    {
        var account = LinuxAccounts.Read().Find(BrokerAddress.ServiceAccount);
        if (account is null || LinuxProcess.EffectiveUserId != account.UserId || LinuxIdentity.RealUserId != account.UserId
            || HasTerminal())
        {
            throw new CommandException(
                "Only systemd runs this command. To start the service, run "
                + $"'{ServicePlatform.AdministratorCommand("service install")}'.",
                ExitCodes.UnsafeEnvironment);
        }
    }

    public IBrokerListener Listen()
    {
        var users = ReadAllowedUsers(Path.Combine(Paths.SettingsDirectory, AllowedUsers.FileName));
        var path = BrokerAddress.ForService(OsFamily.Linux).Location;
        var socket = BrokerSocket.BindInSharedDirectory(path);

        // Without access lists everybody reaches the socket, and the check of every connection is what keeps them out.
        if (!SocketAccessList.TryAdmit(path, users.Select(account => uint.Parse(account, CultureInfo.InvariantCulture))))
        {
            BrokerSocket.OpenToEveryone(path);
        }

        return new UnixSocketListener(socket, path, users.Contains);
    }

    /// <summary>systemd ends the service with a signal, so there is no call to wait for.</summary>
    public void ReportServing(Action stop) => SystemdNotification.Ready();

    /// <exception cref="CommandException">The list is missing or damaged, or somebody other than root can change it.</exception>
    internal static IReadOnlySet<string> ReadAllowedUsers(string path)
    {
        try
        {
            var file = UnixFile.Read(path);
            if (file.Owner != LinuxIdentity.Root || (file.Mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0)
            {
                throw new CommandException(
                    $"{path} can be changed by somebody other than root, so it does not say who may use the service",
                    ExitCodes.UnsafeEnvironment);
            }

            var users = AllowedUsers.Parse(File.ReadAllText(path));

            // An account of another system is as wrong here as any other text.
            return users.All(account => uint.TryParse(account, out _)) ? users : throw new FormatException("Not a user id");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            throw new CommandException(
                $"{path} does not say who may use the service. Write it again with "
                + $"'{ServicePlatform.AdministratorCommand("service install --user <name>")}'.",
                ExitCodes.InvalidUsage);
        }
    }

    private byte[] ReadIdentity()
    {
        var plain = Path.Combine(Paths.DataDirectory, SystemdUnit.PlainIdentityFile);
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

    private static bool HasTerminal()
    {
        try
        {
            UserTerminal.Open().Dispose();
            return true;
        }
        catch (NoTerminalException)
        {
            return false;
        }
    }
}
