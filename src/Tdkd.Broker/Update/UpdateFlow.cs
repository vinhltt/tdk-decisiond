using System.Reflection;
using System.Security.Cryptography;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Platform;
using Tdkd.Broker.Platform.Windows;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Release;

namespace Tdkd.Broker.Update;

/// <param name="Version">Value of <c>--version</c>; null means the newest release.</param>
/// <param name="Force">Install a version again that is already installed.</param>
internal sealed record UpdateOptions(string? Version, bool Force);

/// <summary>
/// Everything an update takes from its surroundings. Tests replace the source, the key and the folders; the program itself
/// has no option or variable for any of them.
/// </summary>
internal sealed record UpdateEnvironment
{
    public required UserEnvironment User { get; init; }

    public required Func<IUserTerminal> OpenTerminal { get; init; }

    public required Func<IReleaseSource> OpenSource { get; init; }

    public required string PublicKeyPem { get; init; }

    /// <summary>The broker program that runs the update. The programs next to it are the ones to replace.</summary>
    public required string RunningProgram { get; init; }

    /// <summary>The version of the running program, as it prints it.</summary>
    public required string RunningVersion { get; init; }

    /// <summary>The platform part of the release files, or null when there is no release for this machine.</summary>
    public required string? Platform { get; init; }

    /// <summary>The folder the broker service runs its own copy from, if there is a service.</summary>
    public required string ServiceFolder { get; init; }

    /// <summary>Returns null on a system where the broker cannot run as a service.</summary>
    public Func<IServiceManager?> FindService { get; init; } = ServicePlatform.FindManager;

    /// <summary>
    /// Whether root runs the update, mostly through sudo. The broker that the user has unlocked then belongs to another account.
    /// </summary>
    public bool IsRoot { get; init; } = !OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess;

    /// <summary>How long the running broker gets to wipe its keys and end.</summary>
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public static UpdateEnvironment ForProcess() => new()
    {
        User = UserEnvironment.Current,
        OpenTerminal = UserTerminal.Open,
        OpenSource = GitHubReleases.Create,
        PublicKeyPem = ReleasePublicKey.ReadPem(),
        RunningProgram = Environment.ProcessPath ?? "",
        RunningVersion =
            typeof(UpdateEnvironment).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion,
        Platform = ProgramFiles.CurrentPlatform(),
        ServiceFolder = ServicePlatform.ProgramFolder,
    };
}

/// <summary>
/// Replaces the installed programs by those of a release: check who can change the install folder, download, check the
/// signature, the checksums and the version, replace both programs, and stop the running broker.
/// </summary>
/// <remarks>The vault is never opened, and nothing is replaced before every check has passed.</remarks>
internal static class UpdateFlow
{
    private const int MaxProgramBytes = 128 * 1024 * 1024;

    /// <exception cref="NoTerminalException">There is no terminal, so it is not the user who asks for the update.</exception>
    /// <exception cref="CommandException">The update cannot go on; the message says why.</exception>
    /// <exception cref="ReleaseVerificationException">What was downloaded is not the release. Nothing was replaced.</exception>
    public static async Task<int> RunAsync(
        UpdateOptions options, UpdateEnvironment environment, CancellationToken cancellationToken)
    {
        using var terminal = environment.OpenTerminal();
        var requested = options.Version is null ? null : ParseVersion(options.Version);
        var platform = environment.Platform
            ?? throw new CommandException("There are no releases for this kind of machine");
        var folder = FindOwnFolder(environment, platform);

        using var source = environment.OpenSource();
        var version = requested ?? await source.FindLatestAsync(cancellationToken);
        if (requested is null && ReleaseVersion.IsNewer(environment.RunningVersion, version))
        {
            terminal.WriteLine(
                $"Version {environment.RunningVersion} is installed, and the newest release is {version}. Nothing was changed. "
                + $"To go back to it, run 'tdkd-broker update --version {version}'.");
            return ExitCodes.Success;
        }

        var (targets, kept) = await FindTargetsAsync(folder, version, options, environment, platform, cancellationToken);
        foreach (var (name, newer) in kept)
        {
            terminal.WriteLine(
                $"{name} keeps version {newer}, because the newest release is {version} and an older version is installed only "
                + "when you name it with --version.");
        }

        if (targets.Count == 0)
        {
            terminal.WriteLine(
                kept.ContainsKey(folder)
                    ? "Nothing was changed."
                    : $"Version {version} is already installed. Use --force to install it again.");
            return ExitCodes.Success;
        }

        // Open before the download, so that a missing permission shows up at once and with nothing changed anywhere.
        var staging = new List<StagingFolder>();
        try
        {
            foreach (var target in targets)
            {
                staging.Add(OpenStaging(target.Folder, version, platform, IsSameFolder(target.Folder, environment.ServiceFolder)));
            }

            terminal.WriteLine($"Downloading version {version}");
            var contents = await DownloadAsync(source, version, platform, environment.PublicKeyPem, cancellationToken);
            terminal.WriteLine("The signature and the checksums are valid");

            var replacements = new List<Replacement>();
            foreach (var (target, stage) in targets.Zip(staging))
            {
                var files = AddAll(stage, contents);

                // Every folder gets its own copy of the checked bytes, and that copy is started, because another process of
                // this user could change a copy in a folder of this user.
                await CheckVersionAsync(files, version, cancellationToken);
                replacements.AddRange(target.Programs.Select(program =>
                    new Replacement(files[program], Path.Combine(target.Folder, program.FileName))));
            }

            cancellationToken.ThrowIfCancellationRequested();
            ProgramFiles.Replace(replacements);
        }
        finally
        {
            staging.ForEach(stage => stage.Dispose());
        }

        terminal.WriteLine($"Installed version {version} in {string.Join(" and ", targets.Select(target => target.Folder))}.");

        // On Windows only the service's own program replaces the service, so any other update leaves it as it was.
        var concernsService = OperatingSystem.IsWindows()
            ? targets.Any(target => IsSameFolder(target.Folder, environment.ServiceFolder))
            : !kept.ContainsKey(environment.ServiceFolder);
        return await StopBrokerAsync(environment, terminal, concernsService);
    }

    /// <summary>
    /// A program learns its own path without links, and some systems reach the folder of the service through one. Taken for two
    /// folders, they would be prepared twice, and the second time fails.
    /// </summary>
    private static bool IsSameFolder(string one, string other) =>
        string.Equals(one, other, StringComparison.OrdinalIgnoreCase)
        || (!OperatingSystem.IsWindows() && UnixFile.IdentityOf(one) is { } folder && folder == UnixFile.IdentityOf(other));

    private static Version ParseVersion(string text) => ReleaseVersion.Parse(text)
        ?? throw new CommandException("The version must be three numbers, for example 1.0.0");

    private static string FindOwnFolder(UpdateEnvironment environment, string platform)
    {
        if (Path.GetFileName(environment.RunningProgram) != ProgramFiles.Broker(platform).FileName)
        {
            throw new CommandException(
                "Only an installed tdkd-broker can update itself. Use the install script instead.");
        }

        return Path.GetDirectoryName(environment.RunningProgram)!;
    }

    /// <summary>
    /// The folders whose programs are not the wanted version yet. Besides the folder of this program that can be the one the
    /// broker service runs from, because a service that keeps an old broker would leave the update half done.
    /// </summary>
    /// <returns>
    /// The folders to update, and those to leave alone with the newer version they have. Only a version that the user named may
    /// replace a newer one.
    /// </returns>
    private static async Task<(IReadOnlyList<Target> Targets, IReadOnlyDictionary<string, string> Kept)> FindTargetsAsync(
        string folder,
        Version version,
        UpdateOptions options,
        UpdateEnvironment environment,
        string platform,
        CancellationToken cancellationToken)
    {
        var (client, broker) = (ProgramFiles.Client(platform), ProgramFiles.Broker(platform));
        List<Target> candidates = [new(folder, [client, broker])];
        var service = environment.ServiceFolder;
        if (!IsSameFolder(service, folder)
            && File.Exists(Path.Combine(service, broker.FileName)))
        {
            candidates.Add(new Target(
                service, File.Exists(Path.Combine(service, client.FileName)) ? [client, broker] : [broker]));
        }

        var targets = new List<Target>();
        var kept = new Dictionary<string, string>();
        foreach (var candidate in candidates)
        {
            CheckWriteAccess(candidate, isServiceFolder: IsSameFolder(candidate.Folder, service));
            var installed = await ReadVersionsAsync(candidate, cancellationToken);
            if (options.Version is null && installed.Find(one => one is not null && ReleaseVersion.IsNewer(one, version)) is { } newer)
            {
                kept.Add(candidate.Folder, newer);
            }
            else if ((options.Force && candidate.Folder == folder) || installed.Exists(one => one != version.ToString()))
            {
                targets.Add(
                    candidate.Folder == folder || !OperatingSystem.IsWindows()
                        ? candidate
                        : throw new CommandException(
                            "The broker service has another version, and only its own program can replace it. "
                            + $"{AsAdministrator(candidate.Folder, broker, version)} After that, update this one."));
            }
        }

        return (targets, kept);
    }

    private static void CheckWriteAccess(Target target, bool isServiceFolder)
    {
        // A program is judged like the folder, and a link as a program is followed the whole way.
        var require = WriteAccess.RuleFor(isServiceFolder);
        try
        {
            require(target.Folder);
            foreach (var program in target.Programs.Select(program => Path.Combine(target.Folder, program.FileName)))
            {
                if (File.Exists(program))
                {
                    require(program);
                }
            }
        }
        catch (CommandException exception) when (exception.ExitCode == ExitCodes.UnsafeEnvironment)
        {
            throw new CommandException(exception.Message + " " + ReinstallAdvice(isServiceFolder), exception.ExitCode);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(
                $"{target.Folder} cannot be examined: {exception.Message}", ExitCodes.InternalError);
        }
    }

    /// <returns>For each program what it prints, or null when it is missing or does not run.</returns>
    private static async Task<List<string?>> ReadVersionsAsync(Target target, CancellationToken cancellationToken)
    {
        var versions = new List<string?>();
        foreach (var program in target.Programs)
        {
            versions.Add(await ProgramFiles.ReadVersionAsync(Path.Combine(target.Folder, program.FileName), cancellationToken));
        }

        return versions;
    }

    /// <summary>
    /// After others could change the folder, somebody may have changed the programs in it as well, and the next update
    /// would start the broker program there with the rights of an administrator. The install script replaces both programs
    /// and does not start one that others could have changed.
    /// </summary>
    private static string ReinstallAdvice(bool isServiceFolder) =>
        "When that is done, install again with the install script"
        + (isServiceFolder ? (OperatingSystem.IsWindows() ? " (with -System)" : " (with --system)") : string.Empty)
        + " and do not update before: somebody may have changed the programs, the tdkd-broker there may already be replaced, and "
        + "the next update would start it with the rights of an administrator.";

    private static StagingFolder OpenStaging(string folder, Version version, string platform, bool isServiceFolder)
    {
        try
        {
            return StagingFolder.Create(folder, WriteAccess.RuleFor(isServiceFolder));
        }
        catch (CommandException exception) when (exception.ExitCode == ExitCodes.UnsafeEnvironment)
        {
            throw new CommandException(exception.Message + " " + ReinstallAdvice(isServiceFolder), exception.ExitCode);
        }
        catch (UnauthorizedAccessException)
        {
            throw new CommandException(
                $"You may not change the programs in {folder}, so nothing was changed. "
                + AsAdministrator(folder, ProgramFiles.Broker(platform), version));
        }
        catch (IOException exception)
        {
            throw new CommandException(
                $"{folder} cannot be prepared for the update, or another update is running: {exception.Message}",
                ExitCodes.InternalError);
        }
    }

    /// <summary>
    /// Names the program in that folder, and on Windows never one in a folder of the user, which other programs could replace
    /// before an administrator starts it.
    /// </summary>
    private static string AsAdministrator(string folder, ReleaseProgram broker, Version version)
    {
        var program = Path.Combine(folder, broker.FileName);
        return !OperatingSystem.IsWindows() ? $"Run 'sudo {program} update --version {version}' first."
            : IsSameFolder(folder, WindowsServiceManager.ProgramFolder)
                ? $"Run '& \"{program}\" update --version {version}' in a PowerShell that was started with \"Run as administrator\"."
                : "Give your account the right to change that folder, or run the install script again.";
    }

    private static async Task<IReadOnlyDictionary<ReleaseProgram, byte[]>> DownloadAsync(
        IReleaseSource source, Version version, string platform, string publicKeyPem, CancellationToken cancellationToken)
    {
        var list = await source.DownloadAsync(
            version, ReleaseAssets.Checksums, SignedChecksums.MaxChecksumsBytes, cancellationToken);
        var signature = await source.DownloadAsync(
            version, ReleaseAssets.Signature, SignedChecksums.MaxSignatureBytes, cancellationToken);
        var checksums = SignedChecksums.Verify(list, signature, publicKeyPem);

        var contents = new Dictionary<ReleaseProgram, byte[]>();
        foreach (var program in new[] { ProgramFiles.Client(platform), ProgramFiles.Broker(platform) })
        {
            var content = await source.DownloadAsync(version, program.Asset, MaxProgramBytes, cancellationToken);
            checksums.Check(program.Asset, SHA256.HashData(content));
            contents.Add(program, content);
        }

        return contents;
    }

    private static Dictionary<ReleaseProgram, string> AddAll(
        StagingFolder stage, IReadOnlyDictionary<ReleaseProgram, byte[]> contents)
    {
        try
        {
            return contents.ToDictionary(entry => entry.Key, entry => stage.Add(entry.Key.FileName, entry.Value));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(
                $"The new programs could not be written: {exception.Message}", ExitCodes.InternalError);
        }
    }

    /// <summary>
    /// The signed list names no version, so an old release could be served again under a newer number. Only the programs
    /// themselves show which release they are from.
    /// </summary>
    private static async Task CheckVersionAsync(
        IReadOnlyDictionary<ReleaseProgram, string> files, Version version, CancellationToken cancellationToken)
    {
        foreach (var (program, file) in files)
        {
            var actual = await ProgramFiles.ReadVersionAsync(file, cancellationToken)
                ?? throw new CommandException(
                    $"The downloaded {program.FileName} does not run on this machine. Nothing was changed.",
                    ExitCodes.InternalError);
            if (actual != version.ToString())
            {
                throw new ReleaseVerificationException(
                    $"The downloaded {program.FileName} is not version {version}, so an old release was served under a new "
                    + "number. Nothing was changed.");
            }
        }
    }

    /// <summary>
    /// Makes the old program stop running: the service starts again, and the broker of this user ends the way
    /// <c>tdkd-broker lock</c> does, because only the user can unlock the next one.
    /// </summary>
    private static async Task<int> StopBrokerAsync(UpdateEnvironment environment, IUserTerminal terminal, bool concernsService)
    {
        var serviceIsCurrent = !concernsService || RestartService(environment.FindService(), terminal);
        var exitCode = await StopOwnBrokerAsync(environment, terminal);
        return serviceIsCurrent ? exitCode : ExitCodes.InternalError;
    }

    /// <summary>
    /// The service manager is asked and not the socket, because an administrator is not on the list of users whom the service
    /// answers. A service that failed is started too: the old program may have been the reason.
    /// </summary>
    /// <returns>False when an administrator asks and the service may not run the new program.</returns>
    private static bool RestartService(IServiceManager? service, IUserTerminal terminal)
    {
        if (service is null)
        {
            return true;
        }

        ServiceState state;
        try
        {
            state = service.ReadState();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CommandException)
        {
            // The programs are replaced already, and the broker of this user still has to stop.
            terminal.WriteLine(
                $"The programs are updated, but it is not known whether the broker service runs: {exception.Message}");
            terminal.WriteLine("If you use the service, restart it:");
            terminal.WriteLine($"  {service.RestartCommand}");
            return !service.IsAdministrator;
        }

        if (!(state.IsRunning || state.HasFailed))
        {
            return true;
        }

        if (!service.IsAdministrator)
        {
            terminal.WriteLine("The broker service still runs the old version. To restart it:");
            terminal.WriteLine($"  {service.RestartCommand}");
            return true;
        }

        try
        {
            service.Restart();
            terminal.WriteLine("The broker service was restarted and runs the new version.");
            return true;
        }
        catch (CommandException exception)
        {
            terminal.WriteLine($"The programs are updated. {exception.Message}");
            return false;
        }
    }

    private static async Task<int> StopOwnBrokerAsync(UpdateEnvironment environment, IUserTerminal terminal)
    {
        var channel = BrokerChannel.ForUser(environment.User);
        var listener = await RunningBroker.FindAsync(channel, environment.StopTimeout);
        if (environment.IsRoot && listener.Kind != ListenerKind.Broker)
        {
            // Whether root even looks at the address of the user depends on sudo. A broker there runs under another account, so it
            // is asked nothing, and only its user can unlock the next one.
            terminal.WriteLine(
                "If you unlocked a broker under your own account, it was not stopped and still runs the old version. To start the "
                + "new one, run 'tdkd-broker lock' and then 'tdkd-broker unlock', without sudo.");
            return ExitCodes.Success;
        }

        if (listener.Kind == ListenerKind.None)
        {
            terminal.WriteLine(
                "No broker of yours answers, so none was stopped. Run 'tdkd-broker unlock' when you need it."
                + RunningBroker.DoubtAbout(channel));
            return ExitCodes.Success;
        }

        var outcome = listener.Kind == ListenerKind.Broker
            ? await RunningBroker.StopAsync(channel, environment.StopTimeout)
            : StopOutcome.GoesOn;
        switch (outcome)
        {
            case StopOutcome.Stopped:
                terminal.WriteLine(
                    "The running broker was stopped and its keys are wiped. Run 'tdkd-broker unlock' to start the new version.");
                return ExitCodes.Success;

            case StopOutcome.Unconfirmed:
                terminal.WriteLine(
                    "The running broker does not answer any more, but it did not confirm that its keys are wiped. Run "
                    + $"'tdkd-broker unlock' to start the new version.{RunningBroker.DoubtAbout(channel)}");
                return ExitCodes.Success;

            default:
                terminal.WriteLine(
                    "The programs are updated, but what listens on the broker socket did not stop. End its process, then run "
                    + "'tdkd-broker unlock'.");
                return ExitCodes.InternalError;
        }
    }

    private sealed record Target(string Folder, IReadOnlyList<ReleaseProgram> Programs);
}
