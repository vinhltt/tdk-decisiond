using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Platform.Windows;
using Tdkd.Broker.Tests.Daemon;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Update;

/// <summary>
/// Updates the programs of a real service of Windows from a release that the real verifier checks. The programs are the
/// published ones, because only those run as a service.
/// </summary>
[Collection(ReplacesPrograms.Name)]
[SupportedOSPlatform("windows")]
public sealed class WindowsServiceUpdateTests : IDisposable
{
    private const string OnlyAdministratorsWrite = "O:BAG:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";

    private static readonly string Broker = Path.Combine(WindowsServiceManager.ProgramFolder, "tdkd-broker.exe");
    private static readonly string Client = Path.Combine(WindowsServiceManager.ProgramFolder, "tdkd.exe");

    private readonly TemporaryDirectory _directory = new();
    private readonly SampleKey _key = new();
    private readonly MemorySource _source = new();
    private readonly ScriptedTerminal _terminal = new();
    private readonly WindowsServiceManager _service = null!;
    private readonly bool _isPrepared;

    public WindowsServiceUpdateTests()
    {
        Assert.SkipUnless(
            OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("TDKD_SERVICE_TESTS") == "1",
            "Installs a service of Windows, so it runs only on a machine that is thrown away (TDKD_SERVICE_TESTS=1)");
        Assert.False(Directory.Exists(WindowsServiceManager.ProgramFolder), $"{WindowsServiceManager.ProgramFolder} exists already");
        _service = new WindowsServiceManager();
        _isPrepared = true;
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(OnlyAdministratorsWrite);
        new DirectoryInfo(WindowsServiceManager.ProgramFolder).Create(security);
    }

    public void Dispose()
    {
        if (_isPrepared)
        {
            _service.Uninstall(keepVault: false);
            Directory.Delete(WindowsServiceManager.ProgramFolder, recursive: true);
        }

        _key.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task The_programs_of_the_service_are_replaced_and_it_runs_the_new_one()
    {
        const string version = "10.20.300";
        var (broker, client) = (Published("tdkd-broker.exe"), Published("tdkd.exe"));
        File.WriteAllBytes(Broker, broker);
        File.WriteAllBytes(Client, client);
        _service.Install(Broker, [Environment.UserName]);
        CreateVault();
        _service.Restart();
        var before = RunningService();
        var installed = await ProgramFiles.ReadVersionAsync(Broker, Cancellation);
        (broker, client) = (WithVersion(broker, installed!, version), WithVersion(client, installed!, version));
        var release = SampleRelease.Create(_key, version);
        (release.Files[SampleRelease.BrokerAsset], release.Files[SampleRelease.ClientAsset]) = (broker, client);
        release.Sign(_key);
        _source.Releases[version] = release;

        var exitCode = await UpdateFlow.RunAsync(new UpdateOptions(version, Force: false), EnvironmentOf(Broker), Cancellation);

        Assert.True(exitCode == ExitCodes.Success, _terminal.Screen);
        Assert.Contains("The broker service was restarted and runs the new version.", _terminal.Screen);
        Assert.Equal(broker, File.ReadAllBytes(Broker));
        Assert.Equal(client, File.ReadAllBytes(Client));
        Assert.True(_service.ReadState().IsRunning);
        Assert.NotEqual(before, RunningService());

        // Still a program that only administrators can change, and the next update removes the rest of this one.
        _service.RequireTrustedProgram(Broker);
        Assert.All(
            Directory.EnumerateFileSystemEntries(WindowsServiceManager.ProgramFolder).Except([Broker, Client]),
            leftover => Assert.StartsWith($"{Broker}.old-", leftover));
    }

    [Fact]
    public async Task Another_program_does_not_update_the_service_and_names_the_one_that_does()
    {
        File.WriteAllBytes(Broker, Published("tdkd-broker.exe"));
        var own = _directory.PathOf("tdkd-broker.exe");
        File.WriteAllBytes(own, Published("tdkd-broker.exe"));

        var refused = await Assert.ThrowsAsync<CommandException>(
            () => UpdateFlow.RunAsync(new UpdateOptions("99.0.0", Force: false), EnvironmentOf(own), Cancellation));

        Assert.Contains("only its own program can replace it", refused.Message);
        Assert.Contains($"'& \"{Broker}\" update --version 99.0.0'", refused.Message);
        Assert.Empty(_source.Asked);
    }

    /// <summary>The owner may give every right to anyone, and the other programs of that user could then change the service.</summary>
    [Fact]
    public async Task A_program_of_the_service_that_belongs_to_the_user_is_not_updated()
    {
        File.WriteAllBytes(Broker, Published("tdkd-broker.exe"));
        File.WriteAllBytes(Client, Published("tdkd.exe"));
        using var identity = WindowsIdentity.GetCurrent();
        var security = new FileSecurity();
        security.SetOwner(identity.User!);
        new FileInfo(Client).SetAccessControl(security);

        var refused = await Assert.ThrowsAsync<CommandException>(
            () => UpdateFlow.RunAsync(new UpdateOptions("99.0.0", Force: false), EnvironmentOf(Broker), Cancellation));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains(Client, refused.Message);
        Assert.Empty(_source.Asked);
    }

    /// <summary>
    /// An update that is killed leaves its folder behind. The next one trusts it only when administrators own it, and Windows
    /// may make the person who runs the update the owner instead.
    /// </summary>
    [Fact]
    public void What_an_update_puts_into_the_folder_of_the_service_belongs_to_administrators()
    {
        var folder = Path.Combine(WindowsServiceManager.ProgramFolder, ".tdkd-update");
        var rule = WriteAccess.RuleFor(isServiceFolder: true);
        using (var staging = StagingFolder.Create(WindowsServiceManager.ProgramFolder, rule))
        {
            var program = staging.Add("tdkd.exe", [1]);

            Assert.True(WriteAccess.IsOfAdministrators(folder), folder);
            WriteAccess.RequireAdministratorsOnly(folder);
            WriteAccess.RequireAdministratorsOnly(program);
        }

        Assert.False(Directory.Exists(folder), folder);

        // What a killed update leaves.
        Directory.CreateDirectory(folder);
        WriteAccess.GiveToAdministrators(folder);
        File.WriteAllBytes(Path.Combine(folder, "tdkd.exe"), [1]);
        using (StagingFolder.Create(WindowsServiceManager.ProgramFolder, rule))
        {
            Assert.Equal(["lock"], Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName));
        }

        // The same folder when it belongs to the person.
        Directory.CreateDirectory(folder);
        using var identity = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetOwner(identity.User!);
        new DirectoryInfo(folder).SetAccessControl(security);

        var refused = Assert.Throws<CommandException>(
            () => StagingFolder.Create(WindowsServiceManager.ProgramFolder, rule));

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains(folder, refused.Message);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static byte[] Published(string program) => File.ReadAllBytes(Path.Combine(
        Path.GetFullPath(Environment.GetEnvironmentVariable("TDKD_BIN_DIR")!, RepositoryRoot.PathOf()), program));

    /// <summary>
    /// The same program, which prints another version. Building a second one would take minutes. The new text takes the place of
    /// the old one, so both have to be equally long.
    /// </summary>
    private static byte[] WithVersion(byte[] program, string installed, string version)
    {
        var (old, next) = (Encoding.UTF8.GetBytes(installed), Encoding.UTF8.GetBytes(version));
        Assert.Equal(old.Length, next.Length);
        byte[] changed = [.. program];
        var count = 0;
        for (var start = 0; changed.AsSpan(start).IndexOf(old) is var found and >= 0; start += found + next.Length)
        {
            next.CopyTo(changed.AsSpan(start + found));
            count++;
        }

        Assert.NotEqual(0, count);
        return changed;
    }

    private static int RunningService() => Assert.Single(Process.GetProcessesByName("tdkd-broker")).Id;

    private void CreateVault()
    {
        NewVault created;
        using (_service.ActAsService())
        {
            created = LocalVault.ForService(_service.Paths).CreateWithIdentity(withRecovery: false);
            created.Session.Payload.Profiles.Add(new VaultProfile { Name = "sample-dev" });
            created.Session.Save(created.Session.Payload);
        }

        using (created)
        {
            _service.StoreIdentity(created.Identity);
        }
    }

    private UpdateEnvironment EnvironmentOf(string program) => UpdateEnvironment.ForProcess() with
    {
        User = UserEnvironment.Current with { Home = _directory.PathOf("home"), Variable = _ => null },
        OpenTerminal = () => _terminal,
        OpenSource = () => _source,
        PublicKeyPem = _key.PublicPem,
        RunningProgram = program,
    };
}
