using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Linux;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Vault;

namespace Tdkd.Broker.Platform;

/// <summary>Accounts besides root and the service can read what opens the vault.</summary>
/// <param name="Path">The file or folder that is open to them.</param>
/// <param name="Remedy">The command that closes it again.</param>
internal sealed record IdentityExposure(string Path, string Remedy);

/// <summary>
/// The folders of the service on Linux and macOS, and what has to be true about them before a command of root uses them. Nothing
/// here changes anything.
/// </summary>
/// <remarks>
/// Whoever decides what is in the data folder decides for which identity the next key is encrypted. So the folders are no links,
/// which could lead somewhere else the next time, nobody else can put others in their place, and nothing in the data folder comes
/// from another account.
/// </remarks>
/// <param name="administrator">Who may own them besides the service. Only a test names somebody other than root.</param>
[UnsupportedOSPlatform("windows")]
internal sealed class ServiceFolders(ServicePaths paths, uint administrator = UnixIdentity.Root)
{
    private const UnixFileMode EnteredByOthers = UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
    private const UnixFileMode ReadByOthers = UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private const string NothingChanged = " Nothing was changed. ";
    private const string MoveAway = "Find out who made it before you move it away, and then run the command again.";

    /// <summary>The service cannot do without these, and it only gets to them when they are its own.</summary>
    private static readonly string[] NeededByService =
        [VaultStore.FileName, ServiceIdentitySource.PlainFile, SystemdUnit.EncryptedIdentityFile];

    private readonly string _identity = Path.Combine(paths.DataDirectory, ServiceIdentitySource.PlainFile);

    /// <summary>Also for folders that do not exist yet: then it is about the place where they will be.</summary>
    /// <exception cref="CommandException">Somebody else decides, or could decide, where the files of the service are.</exception>
    public void RequirePlaces()
    {
        foreach (var folder in (string[])[paths.SettingsDirectory, paths.DataDirectory, paths.RuntimeDirectory])
        {
            var entry = UnixFile.FindEntry(folder);
            if (entry is { IsDirectory: false })
            {
                throw Refusal(
                    entry.IsLink
                        ? $"{folder} is a link, so whoever can change it decides which files the service uses."
                        : $"{folder} is not a folder.",
                    MoveAway);
            }

            // Only the other two are ever the service's own.
            if (entry is not null && folder == paths.SettingsDirectory)
            {
                RequireOwner(folder, entry, service: null);
            }

            var above = Path.GetDirectoryName(folder)!;
            while (!Directory.Exists(above))
            {
                above = Path.GetDirectoryName(above)!;
            }

            RequireOnlyRootChanges(above);
        }
    }

    /// <param name="service">The account of the service, or null when there is none yet.</param>
    /// <exception cref="CommandException">What is in the folders may come from somebody else.</exception>
    public void RequireTrusted(uint? service)
    {
        RequirePlaces();
        if (Directory.Exists(paths.SettingsDirectory))
        {
            RequireOnlyRootChanges(paths.SettingsDirectory);
        }

        foreach (var folder in (string[])[paths.DataDirectory, paths.RuntimeDirectory])
        {
            if (UnixFile.FindEntry(folder) is not { } entry)
            {
                continue;
            }

            RequireOwner(folder, entry, service);
            if (WriteAccess.OthersCanChange(folder, entry.Owner))
            {
                throw Refusal(
                    $"Accounts other than root and the service can change {folder}.", CloseFolder("the service"));
            }
        }

        foreach (var path in DataFiles())
        {
            if (FindProblem(path, service) is { } problem)
            {
                throw Refusal(problem, MoveAway);
            }
        }
    }

    /// <summary>For a command that opens the vault with the rights of the service, or puts a key into it.</summary>
    /// <exception cref="CommandException">
    /// What is in the folders may come from somebody else, can be read by others, or is closed to the service.
    /// </exception>
    public void RequireUsable(uint service)
    {
        RequireTrusted(service);
        RequireClosed(service);
        foreach (var path in NeededByService.Select(name => Path.Combine(paths.DataDirectory, name)).Prepend(paths.DataDirectory))
        {
            if (UnixFile.FindEntry(path) is { } entry && entry.Owner != service)
            {
                throw Refusal(
                    $"{path} belongs to root, as a file does that was copied with sudo, so the service cannot use it.",
                    $"Run '{ServicePlatform.AdministratorCommand("service install")}', which gives it to the service.");
            }
        }
    }

    /// <exception cref="CommandException">Others can read what opens the vault.</exception>
    public void RequireClosed(uint? service)
    {
        if (FindExposure(service) is { } exposure)
        {
            throw Refusal(
                $"Accounts other than root and the service can read {exposure.Path}, and what opens the vault is there.",
                "If the service has keys already, replace them at their providers. "
                + $"Then run '{exposure.Remedy}' and this command again.");
        }
    }

    /// <summary>
    /// Adds to the state of the service whether others can read what opens the vault. An administrator may have closed the folders in
    /// a way that this account cannot tell, and the rest of the state holds all the same.
    /// </summary>
    public ServiceState Examine(ServiceState state, uint? service)
    {
        try
        {
            return state with { Exposure = FindExposure(service) };
        }
        catch (IOException exception)
        {
            return state with { NotExamined = exception.Message };
        }
    }

    /// <summary>
    /// Says whether others can read what opens the vault. This takes no rights as long as the folders are as the installation made
    /// them: one that is closed to everybody else tells enough.
    /// </summary>
    /// <exception cref="IOException">This account may not look, or something else is in the way.</exception>
    public IdentityExposure? FindExposure(uint? service)
    {
        var folder = paths.DataDirectory;
        if (UnixFile.FindEntry(folder) is null)
        {
            return null;
        }

        // A new file gets the entries that its folder passes on, so they count even before there is an identity.
        if (AdmitsOthers(folder, service))
        {
            return new IdentityExposure(folder, $"sudo chmod -R -N '{folder}'");
        }

        if ((UnixFile.Read(folder).Mode & EnteredByOthers) == 0 || UnixFile.FindEntry(_identity) is null)
        {
            return null;
        }

        return AdmitsOthers(_identity, service) ? new IdentityExposure(_identity, $"sudo chmod -N '{_identity}'")
            : (UnixFile.Read(_identity).Mode & ReadByOthers) != 0 ? new IdentityExposure(_identity, $"sudo chmod go= '{_identity}'")
            : null;
    }

    /// <summary>The files in the data folder that are not the service's own, or that a list opens for others.</summary>
    public IReadOnlyList<string> FindFilesToTakeOver(uint service) =>
        [.. DataFiles().Where(path => UnixFile.FindEntry(path) is { } entry && (entry.Owner != service || AdmitsOthers(path, service)))];

    /// <returns>Why a file in the data folder must not be used or given to the service, or null when nothing is wrong.</returns>
    public string? FindProblem(string path, uint? service) => UnixFile.FindEntry(path) switch
    {
        // The service replaces its files as a whole, so one can be gone by now.
        null => null,
        { IsLink: true } => $"{path} is a link, and the service has none.",
        { } entry when !MayOwn(entry.Owner, service) => BelongsToOther(path),

        // The service can write to the folder. Giving it a file that is also somewhere else would give it the other one too.
        { IsDirectory: false, Names: > 1 } entry when entry.Owner != service => $"{path} has a second name, so it may be a file of the system.",
        _ => null,
    };

    private static string BelongsToOther(string path) => $"{path} belongs to another account, so what it holds cannot be trusted.";

    /// <summary>
    /// How to take away what others may do, for the folder alone: they may have put something into it, and giving that to root or the
    /// service would hide where it comes from.
    /// </summary>
    /// <param name="owner">Who has to own the folder.</param>
    private static string CloseFolder(string owner) =>
        $"The folder itself must belong to {owner}; 'chmod go-w' takes the write access of others away, and "
        + (OperatingSystem.IsMacOS() ? "'chmod -N'" : "'setfacl -b'") + " takes away the extra access rules of an ACL. Leave the owner "
        + "of what is in it as it is, because it shows who put it there.";

    private static CommandException Refusal(string problem, string advice) =>
        new(problem + NothingChanged + advice, ExitCodes.UnsafeEnvironment);

    /// <summary>Only macOS has lists that count on top of the mode. On Linux they allow no more than the group part of the mode.</summary>
    private bool AdmitsOthers(string path, uint? service) =>
        OperatingSystem.IsMacOS() && MacAccessList.AdmitsOthers(path, service ?? administrator);

    private bool MayOwn(uint owner, uint? service) => owner == administrator || owner == service;

    private IEnumerable<string> DataFiles() =>
        Directory.Exists(paths.DataDirectory) ? Directory.EnumerateFileSystemEntries(paths.DataDirectory) : [];

    private void RequireOwner(string folder, UnixEntry entry, uint? service)
    {
        if (!MayOwn(entry.Owner, service))
        {
            throw Refusal(BelongsToOther(folder), MoveAway);
        }
    }

    private void RequireOnlyRootChanges(string folder)
    {
        if (WriteAccess.FindChangeable(folder, administrator) is { } changeable)
        {
            throw Refusal(
                $"Users other than root can change {changeable}, so they could replace the files of the service.",
                CloseFolder("root"));
        }
    }
}
