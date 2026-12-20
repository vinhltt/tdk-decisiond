using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Install;

/// <summary>
/// <c>install.ps1 -System</c>: the broker service trusts the programs in that folder, so only administrators may be able to
/// change them.
/// </summary>
[Collection(InstallsPrograms.Name)]
[SupportedOSPlatform("windows")]
public sealed class WindowsSystemInstallScriptTests : IAsyncLifetime
{
    private const string OnlyAdministrators = "O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";
    private const string UsersAsWell = "O:BAG:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1301bf;;;BU)";

    private readonly InstallUser _user;
    private readonly ThrowawayKey _key = new();
    private LocalReleases _server = null!;
    private SignedRelease _release = null!;

    public WindowsSystemInstallScriptTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Linux and macOS have a script of their own");
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "Needs an administrator");
        _user = new InstallUser();
    }

    public static TheoryData<string> Shells => ["pwsh", "powershell"];

    public async ValueTask InitializeAsync()
    {
        _server = await LocalReleases.StartAsync();
        _release = await SignedRelease.CreateAsync(_key);
        _server.Offered[_release.Version] = _release;
        _server.Latest = _release.Version;
    }

    public async ValueTask DisposeAsync()
    {
        _user?.Dispose();
        _key.Dispose();
        if (_server is not null)
        {
            await _server.DisposeAsync();
        }
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task Both_programs_are_installed_where_only_administrators_can_change_them(string shell)
    {
        InstallSmoke.RequireSystemInstall();
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "tdkd");
        string[] programs = [Path.Combine(folder, "tdkd.exe"), Path.Combine(folder, "tdkd-broker.exe")];
        Assert.False(Directory.Exists(folder), $"{folder} exists already");
        using var path = StoredPath.OfComputer();
        var before = path.Entries;
        try
        {
            var first = await RunAsync(InstallScript.Trusting(_key.PublicPem), shell);
            var second = await RunAsync(InstallScript.Trusting(_key.PublicPem), shell);

            Assert.All([first, second], result => Assert.True(
                result.ExitCode == 0, $"Exit code {result.ExitCode}\n{result.StandardOutput}\n{result.StandardError}"));
            Assert.Equal(programs, Directory.EnumerateFileSystemEntries(folder).OrderBy(file => file.Length));
            Assert.All(programs, program => Assert.Equal(_release.Version, SignedRelease.ReadVersionAsync(program).Result));
            AssertOnlyAdministratorsWrite(new DirectoryInfo(folder).GetAccessControl());
            Assert.All(programs, program => AssertOnlyAdministratorsWrite(new FileInfo(program).GetAccessControl()));

            // The folder of the user is not touched, and other entries stay as they are.
            Assert.Equal([.. before, folder], path.Entries);
            Assert.DoesNotContain(folder, _user.Path.Entries);
            Assert.Empty(_user.InstalledFiles);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task A_folder_that_other_users_can_change_is_refused(string shell)
    {
        var parent = CreateFolder(_user.PathOf("programs"), OnlyAdministrators);
        var target = CreateFolder(Path.Combine(parent, "tdkd"), UsersAsWell);

        await AssertRefusedAsync(shell, parent, $"{target} can be changed by users other than the administrators");
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task A_folder_below_one_that_other_users_can_change_is_refused(string shell)
    {
        var parent = CreateFolder(_user.PathOf("programs"), UsersAsWell);

        await AssertRefusedAsync(shell, parent, $"{parent} can be changed by users other than the administrators");

        Assert.False(Directory.Exists(Path.Combine(parent, "tdkd")));
    }

    /// <summary>The owner may give every right to anyone, whatever the list says now.</summary>
    [Theory]
    [MemberData(nameof(Shells))]
    public async Task A_folder_that_belongs_to_somebody_else_is_refused(string shell)
    {
        var parent = CreateFolder(_user.PathOf("programs"), OnlyAdministrators);
        var target = CreateFolder(Path.Combine(parent, "tdkd"), OnlyAdministrators);
        var changed = await ProcessRunner.RunAsync("icacls", [target, "/setowner", "*S-1-5-32-545"]);
        Assert.True(changed.ExitCode == 0, changed.StandardOutput + changed.StandardError);

        await AssertRefusedAsync(shell, parent, $"{target} does not belong to the administrators");
    }

    [Theory]
    [MemberData(nameof(Shells))]
    public async Task A_folder_that_points_to_another_place_is_refused(string shell)
    {
        var parent = CreateFolder(_user.PathOf("programs"), OnlyAdministrators);
        var elsewhere = CreateFolder(_user.PathOf("elsewhere"), OnlyAdministrators);
        var target = Path.Combine(parent, "tdkd");
        Directory.CreateSymbolicLink(target, elsewhere);

        await AssertRefusedAsync(shell, parent, $"{target} only points to another place");

        Assert.Empty(Directory.EnumerateFileSystemEntries(elsewhere));
    }

    private async Task AssertRefusedAsync(string shell, string programFiles, string reason)
    {
        using var path = StoredPath.OfComputer();
        var before = path.Entries;

        var result = await RunAsync(InstallScript.Trusting(_key.PublicPem).WithProgramFilesAt(programFiles), shell);

        Assert.NotEqual(0, result.ExitCode);
        InstallScript.AssertSays(reason, result.StandardError);
        Assert.Empty(Directory.EnumerateFiles(programFiles, "*", SearchOption.AllDirectories));
        Assert.Equal(before, path.Entries);
    }

    private Task<ProcessResult> RunAsync(InstallScript script, string shell) =>
        script.RunAsync(_user, _server.BaseUrl, shell, ["-System"]);

    private static string CreateFolder(string path, string descriptor)
    {
        var security = new DirectorySecurity();
        security.SetSecurityDescriptorSddlForm(descriptor);
        return FileSystemAclExtensions.CreateDirectory(security, path).FullName;
    }

    private static void AssertOnlyAdministratorsWrite(FileSystemSecurity security)
    {
        const FileSystemRights harmless = FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize;
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        Assert.Equal(administrators, security.GetOwner(typeof(SecurityIdentifier)));
        var others = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>()
            .Where(rule => !rule.IdentityReference.Equals(administrators) && !rule.IdentityReference.Equals(system))
            .ToList();
        Assert.NotEmpty(others);
        Assert.All(others, rule => Assert.Equal((FileSystemRights)0, rule.FileSystemRights & ~harmless));
    }
}
