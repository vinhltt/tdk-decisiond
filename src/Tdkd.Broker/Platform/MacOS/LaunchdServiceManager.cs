using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault.Storage;

namespace Tdkd.Broker.Platform.MacOS;

/// <summary>Sets the broker up as a system service of launchd with an account of its own.</summary>
/// <remarks>
/// What launchctl prints is made for people and may change between versions. Where its exit code says enough, only that is used.
/// </remarks>
[SupportedOSPlatform("macos")]
internal sealed class LaunchdServiceManager() : UnixServiceManager(ServicePaths.For(OsFamily.MacOS))
{
    private const string Launchctl = "launchctl";

    private static readonly TimeSpan LookInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>Longer than the job gives the service to stop.</summary>
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(40);

    /// <summary>The first start of a new program can wait for a malware scan.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(60);

    public override string LogCommand => $"sudo tail -n 20 '{DataFile(LaunchdJob.LogFile)}'";

    /// <summary>The commands of launchd differ for a job that runs, one that was stopped and one that was switched off.</summary>
    public override string RestartCommand => ServicePlatform.AdministratorCommand("service install");

    public override ServiceState ReadState()
    {
        string job;
        try
        {
            job = File.ReadAllText(LaunchdJob.FilePath);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return ServiceState.NotInstalled;
        }

        var hasVault = LaunchdJob.HasVault(job);
        var isLoaded = IsLoaded();
        var isServing = IsServing();
        return new ServiceState
        {
            IsInstalled = true,
            IsRunning = isServing,

            // launchd starts a job with a vault at once and again after every failure, so it is expected to serve.
            HasFailed = hasVault && isLoaded && !isServing,
            StartsWithSystem = !LaunchdJob.IsSwitchedOff(
                Encoding.UTF8.GetString(SystemProgram.Run(Launchctl, ["print-disabled", "system"]).Output)),
            Identity = hasVault ? IdentityProtection.FilePermissions : IdentityProtection.None,
            Users = AllowedNames(),
        };
    }

    /// <summary>Loads the job again and does not only restart its process, because the file of the job may have changed.</summary>
    public override void Restart()
    {
        Unload();
        Load();
        WaitUntilServing();
    }

    public override void StoreIdentity(ReadOnlySpan<byte> identity)
    {
        using (ActAsService())
        {
            PrivateFile.Replace(DataFile(ServiceIdentitySource.PlainFile), identity);
        }

        // Now the service has something to serve.
        WriteJob(InstalledProgram);
    }

    public override byte[] ReadIdentity()
    {
        using (ActAsService())
        {
            return File.Exists(DataFile(ServiceIdentitySource.PlainFile))
                ? SecretFile.Read(DataFile(ServiceIdentitySource.PlainFile))
                : throw IdentityIsMissing();
        }
    }

    /// <summary>Every Mac has launchd.</summary>
    protected override void RequireServiceSupport()
    {
    }

    protected override UnixAccount? FindServiceAccount() => MacAccounts.Find(BrokerAddress.ServiceAccount);

    protected override UnixAccount CreateServiceAccount() => MacAccounts.CreateForService();

    protected override void DeleteServiceAccount() => MacAccounts.DeleteForService();

    protected override UnixAccount? FindUser(string name) => MacAccounts.Find(name);

    protected override UnixAccount? FindUser(uint userId) => MacAccounts.Find(userId);

    protected override void InstallService(string program, UnixAccount account)
    {
        // The list of users and the vault are below this folder, so nobody may put another one in its place.
        WriteAccess.RequireExclusiveWithParents(Paths.SettingsDirectory);

        // Everybody may look for the socket, and only the service can put one there.
        Directory.CreateDirectory(Paths.RuntimeDirectory, PublicDirectory);
        File.SetUnixFileMode(Paths.RuntimeDirectory, PublicDirectory);
        UnixIdentity.GiveTo(Paths.RuntimeDirectory, account.UserId, account.GroupId);

        // launchd would create the log itself. Made here, it certainly belongs to the service and is closed to others.
        using (ActAsService())
        {
            new FileStream(
                DataFile(LaunchdJob.LogFile),
                new FileStreamOptions
                {
                    Mode = FileMode.OpenOrCreate,
                    Access = FileAccess.Write,
                    Share = FileShare.ReadWrite,
                    UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite,
                }).Dispose();
        }

        WriteJob(program);
        if (HasVault)
        {
            // Without it launchd would wait for a reason to start the job, and nobody would learn what is wrong.
            if (!File.Exists(DataFile(ServiceIdentitySource.PlainFile)))
            {
                throw IdentityIsMissing();
            }

            Restart();
        }
        else
        {
            Unload();
            Load();
        }
    }

    protected override void RemoveService()
    {
        Unload();
        File.Delete(LaunchdJob.FilePath);
    }

    private void WriteJob(string program) => WritePublicFile(
        LaunchdJob.FilePath,
        Encoding.UTF8.GetBytes(LaunchdJob.Render(program, Paths, File.Exists(DataFile(ServiceIdentitySource.PlainFile)))));

    private static void Load()
    {
        // An administrator may have switched the job off, and launchd remembers that also for a later job of the same name.
        SystemProgram.Require(Launchctl, "enable", LaunchdJob.Target);
        string[] load = ["bootstrap", "system", LaunchdJob.FilePath];

        // launchd refuses a job for a moment after it took the old one away.
        var result = SystemProgram.Run(Launchctl, load);
        for (var attempt = 1; attempt < 10 && !result.Succeeded; attempt++)
        {
            Thread.Sleep(TimeSpan.FromSeconds(1));
            result = SystemProgram.Run(Launchctl, load);
        }

        if (!result.Succeeded)
        {
            throw SystemProgram.Failed(Launchctl, load, result);
        }
    }

    /// <summary>Returns when the process of the service is gone as well. Fails only when it stays.</summary>
    private static void Unload()
    {
        if (IsLoaded())
        {
            // It can return while the service still stops, and then reports a failure.
            SystemProgram.Run(Launchctl, ["bootout", LaunchdJob.Target], timeout: StopLimit);
        }

        for (var waited = TimeSpan.Zero; waited < StopLimit; waited += LookInterval)
        {
            if (!IsLoaded() && FindProcesses().Count == 0)
            {
                return;
            }

            Thread.Sleep(LookInterval);
        }

        throw new CommandException("The broker service did not stop in time.", ExitCodes.InternalError);
    }

    private void WaitUntilServing()
    {
        var hasStarted = false;
        for (var waited = TimeSpan.Zero; waited < StartLimit; waited += LookInterval)
        {
            if (IsServing())
            {
                return;
            }

            // A process that came and went failed, and the next one would do the same.
            var runs = FindProcesses().Count > 0;
            if (hasStarted && !runs)
            {
                break;
            }

            hasStarted |= runs;
            Thread.Sleep(LookInterval);
        }

        throw DidNotStart();
    }

    private static bool IsLoaded() => SystemProgram.Run(Launchctl, ["print", LaunchdJob.Target]).Succeeded;

    private bool IsServing()
    {
        try
        {
            return FindProcesses().Contains(File.ReadAllText(Path.Combine(Paths.RuntimeDirectory, LaunchdJob.ServingFile)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The processes that the account of the service started. A command of the administrator that only acts as the service is
    /// not among them.
    /// </summary>
    private static IReadOnlyList<string> FindProcesses()
    {
        if (MacAccounts.Find(BrokerAddress.ServiceAccount) is not { } account)
        {
            return [];
        }

        // Finds nothing with exit code 1.
        var found = SystemProgram.Run("pgrep", ["-U", account.UserId.ToString(CultureInfo.InvariantCulture)]);
        return Encoding.ASCII.GetString(found.Output).Split('\n', StringSplitOptions.RemoveEmptyEntries);
    }
}
