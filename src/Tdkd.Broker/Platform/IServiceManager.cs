using Tdkd.Broker.Commands;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Platform;

/// <summary>How the identity that opens the service's vault is kept while the service does not run.</summary>
internal enum IdentityProtection
{
    /// <summary>There is no identity yet, because no key was provisioned.</summary>
    None,

    /// <summary>In a file that only the account of the service can read.</summary>
    FilePermissions,

    /// <summary>Encrypted with a key of the machine, such as one in its security chip.</summary>
    Encrypted,
}

/// <summary>What anybody may know about the service. Reading it takes no special rights.</summary>
internal sealed record ServiceState
{
    public static ServiceState NotInstalled { get; } = new();

    public bool IsInstalled { get; init; }

    public bool IsRunning { get; init; }

    /// <summary>The service manager gave up on the service, or its last start failed.</summary>
    public bool HasFailed { get; init; }

    public bool StartsWithSystem { get; init; }

    public IdentityProtection Identity { get; init; }

    /// <summary>What lets other accounts read the identity, or null when nothing does. Windows is not examined for this.</summary>
    public IdentityExposure? Exposure { get; init; }

    /// <summary>Why this account cannot tell whether others can read the identity, or null when that was examined.</summary>
    public string? NotExamined { get; init; }

    /// <summary>
    /// Names of the users who may use the service, or their ids when they have no name. Empty as well when the list cannot be read.
    /// </summary>
    public IReadOnlyList<string> Users { get; init; } = [];

    /// <summary>Why this account cannot tell who may use the service, or null when the list was read.</summary>
    public string? UsersNotRead { get; init; }
}

/// <summary>
/// Everything that an administrator's command needs from the operating system to set up, change and remove the broker
/// service. Each system has one implementation; see <see cref="ServicePlatform"/>.
/// </summary>
/// <remarks>
/// Failures that the user has to know about are <see cref="CommandException"/>; their message says what to do. The identity
/// is a secret: it goes to another program only through a pipe, and never into an argument, a variable or a message.
/// </remarks>
internal interface IServiceManager
{
    ServicePaths Paths { get; }

    /// <summary>Command that shows what the service printed, for a message about a failure.</summary>
    string LogCommand { get; }

    /// <summary>Command that restarts the service, for a message to someone who is not an administrator right now.</summary>
    string RestartCommand { get; }

    /// <summary>
    /// True when this process has the rights to change the service. Every member below except <see cref="ReadState"/> needs
    /// them, and the commands check this first.
    /// </summary>
    bool IsAdministrator { get; }

    /// <summary>
    /// For a system where an administrator starts programs by the name that the user knows: refuses a program that others can
    /// replace, before it uses any right. Nothing is refused where this is not a danger of its own.
    /// </summary>
    /// <param name="program">The program that runs the command.</param>
    /// <exception cref="CommandException">The message says which program to use instead.</exception>
    void RequireTrustedProgram(string program)
    {
    }

    /// <summary>Needs no rights, and reports a service that is not installed when this system cannot run one.</summary>
    ServiceState ReadState();

    /// <summary>
    /// Creates the account, the folders and the service, and lets it start with the system. Running it again repairs or
    /// updates an installation. The service is started only when it has a vault.
    /// </summary>
    /// <param name="program">
    /// The broker program that the service runs. Refused when someone other than an administrator could replace it.
    /// </param>
    /// <param name="users">
    /// Names of the users who may use the service; they replace the present ones. When empty, the present ones stay, and a
    /// new service gets the user who started this command.
    /// </param>
    void Install(string program, IReadOnlyList<string> users);

    /// <summary>Stops and removes the service, its account and its settings.</summary>
    /// <param name="keepVault">
    /// Leaves the data folder to administrators alone. A later <see cref="Install"/> takes it over again.
    /// </param>
    void Uninstall(bool keepVault);

    /// <summary>Looks with the rights of an administrator, because nobody else may look into the data folder.</summary>
    bool HasVault { get; }

    /// <summary>Starts the service, or restarts it when it runs, and returns once it serves requests.</summary>
    /// <exception cref="CommandException">The service does not serve.</exception>
    void Restart();

    /// <summary>
    /// Until the result is disposed, this process touches files with the rights of the service's account. What it creates
    /// belongs to the service, and a link inside the service's folder leads nowhere the service could not go itself.
    /// Programs that need an administrator cannot be started meanwhile.
    /// </summary>
    /// <remarks>
    /// On Windows nobody can take those rights. There the folder decides who may use a new file, and an account that may not
    /// create links has nothing to lead an administrator somewhere else with.
    /// </remarks>
    /// <exception cref="CommandException">What is in the folder may come from somebody else, or can be read by others.</exception>
    IDisposable ActAsService();

    /// <summary>Keeps the identity of a new vault for the next start of the service, as well protected as the system can.</summary>
    /// <param name="identity">The text of the identity; the caller zeroes it.</param>
    void StoreIdentity(ReadOnlySpan<byte> identity);

    /// <summary>Returns the stored identity in a pinned buffer that the caller zeroes.</summary>
    /// <exception cref="CommandException">There is none, or it cannot be decrypted on this machine.</exception>
    byte[] ReadIdentity();
}
