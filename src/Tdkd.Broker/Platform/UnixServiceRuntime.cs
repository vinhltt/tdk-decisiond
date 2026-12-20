using System.Globalization;
using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Broker.Terminal;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Platform;

/// <summary>What the running service has in common on Linux and macOS: its account, its socket and the users it admits.</summary>
/// <param name="serviceManager">Name of the program that runs the service, for a message.</param>
[UnsupportedOSPlatform("windows")]
internal abstract class UnixServiceRuntime(OsFamily os, string serviceManager) : IServiceRuntime
{
    public ServicePaths Paths { get; } = ServicePaths.For(os);

    public abstract IIdentitySource Identity { get; }

    /// <summary>
    /// Nothing is secret about the command itself. The check keeps a person from starting a second broker by hand that
    /// looks like the service but has none of its limits.
    /// </summary>
    public void RequireServiceProcess()
    {
        var account = FindServiceAccount();
        if (account is null || UnixIdentity.EffectiveUserId != account.UserId || UnixIdentity.RealUserId != account.UserId
            || HasTerminal())
        {
            throw new CommandException(
                $"Only {serviceManager} runs this command. To start the service, run "
                + $"'{ServicePlatform.AdministratorCommand("service install")}'.",
                ExitCodes.UnsafeEnvironment);
        }
    }

    public IBrokerListener Listen()
    {
        var users = ReadAllowedUsers(Path.Combine(Paths.SettingsDirectory, AllowedUsers.FileName));
        var path = BrokerAddress.ForService(os).Location;
        var socket = BrokerSocket.BindInSharedDirectory(path);

        // Without access lists everybody reaches the socket, and the check of every connection is what keeps them out.
        if (!TryAdmit(path, users.Select(account => uint.Parse(account, CultureInfo.InvariantCulture))))
        {
            BrokerSocket.OpenToEveryone(path);
        }

        return new UnixSocketListener(socket, path, users.Contains);
    }

    public abstract void ReportServing(Action stop);

    /// <exception cref="CommandException">The list is missing or damaged, or somebody other than root can change it.</exception>
    internal static IReadOnlySet<string> ReadAllowedUsers(string path)
    {
        try
        {
            var file = UnixFile.Read(path);
            if (file.Owner != UnixIdentity.Root || (file.Mode & (UnixFileMode.GroupWrite | UnixFileMode.OtherWrite)) != 0
                || (OperatingSystem.IsMacOS() && MacAccessList.OthersCanChange(path, UnixIdentity.Root)))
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

    protected abstract UnixAccount? FindServiceAccount();

    /// <summary>
    /// Lets named users connect to a socket that only its owner reaches otherwise. Returns false when the file system cannot
    /// do that.
    /// </summary>
    protected abstract bool TryAdmit(string socketPath, IEnumerable<uint> users);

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
