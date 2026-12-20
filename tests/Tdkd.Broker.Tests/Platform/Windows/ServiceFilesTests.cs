using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform.Windows;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Platform.Windows;

/// <summary>Real access lists, on folders in a temporary directory.</summary>
[SupportedOSPlatform("windows")]
public sealed class ServiceFilesTests : IDisposable
{
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Users = new(WellKnownSidType.BuiltinUsersSid, null);

    /// <summary>An entry for this account is for whoever owns the file.</summary>
    private static readonly SecurityIdentifier Owner = new("S-1-3-4");

    private readonly TemporaryDirectory _directory = new();
    private readonly ServiceFiles _files;

    public ServiceFilesTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows has access lists of its own kind");
        Assert.SkipUnless(Environment.IsPrivilegedProcess, "Needs an administrator");
        _files = new ServiceFiles(new ServicePaths(Settings, Data, ""));
    }

    private string Settings => _directory.PathOf("tdkd");

    private string Data => _directory.PathOf("tdkd", "data");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public void New_folders_are_closed_to_everybody_else()
    {
        _files.Prepare();
        File.WriteAllText(_files.VaultFile, "sample");

        Assert.Equal([Administrators, LocalSystem, Owner, Users], AccountsIn(new DirectoryInfo(Settings)));
        Assert.Equal([Administrators, LocalSystem, Owner, ServiceFiles.Service], AccountsIn(new DirectoryInfo(Data)));
        Assert.Equal([Administrators, LocalSystem, Owner, ServiceFiles.Service], AccountsIn(new FileInfo(_files.VaultFile)));
        Assert.All([Settings, Data], folder => Assert.True(new DirectoryInfo(folder).GetAccessControl().AreAccessRulesProtected));
        Assert.Equal(FileSystemRights.ReadPermissions, RightsOf(Owner, _files.VaultFile));
        Assert.False(RightsOf(Users, new DirectoryInfo(Settings)).HasFlag(FileSystemRights.WriteData));
    }

    [Fact]
    public void An_existing_folder_and_its_files_lose_every_other_entry()
    {
        _files.Prepare();
        StoreVault();
        _files.WriteAllowedUsers("sample"u8.ToArray());
        Allow(Users, Data);
        Allow(Users, _files.VaultFile);
        Allow(Users, _files.AllowedUsersFile);
        Assert.Contains(Users, AccountsIn(new FileInfo(_files.VaultFile)));

        _files.Prepare();

        Assert.DoesNotContain(Users, AccountsIn(new DirectoryInfo(Data)));
        Assert.DoesNotContain(Users, AccountsIn(new FileInfo(_files.VaultFile)));
        Assert.False(RightsOf(Users, _files.AllowedUsersFile).HasFlag(FileSystemRights.WriteData));
        Assert.Equal("sample", File.ReadAllText(_files.VaultFile));
    }

    [Theory]
    [InlineData("tdkd")]
    [InlineData("tdkd/data")]
    [InlineData("tdkd/data/vault.age")]
    [InlineData("tdkd/allowed-users")]
    public void What_belongs_to_another_account_is_not_taken_over(string entry)
    {
        _files.Prepare();
        StoreVault();
        _files.WriteAllowedUsers("sample"u8.ToArray());
        var path = Path.GetFullPath(_directory.PathOf(entry));
        GiveTo(BrokerPipe.OwnAccount, path);

        var refused = Assert.Throws<CommandException>(_files.Prepare);

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains($"{path} belongs to another account", refused.Message);
    }

    [Fact]
    public void A_folder_that_points_elsewhere_is_refused_and_its_target_is_left_alone()
    {
        var target = Directory.CreateDirectory(_directory.PathOf("target"));
        var before = target.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
        Directory.CreateSymbolicLink(Settings, target.FullName);

        var refused = Assert.Throws<CommandException>(_files.Prepare);

        Assert.Equal(ExitCodes.UnsafeEnvironment, refused.ExitCode);
        Assert.Contains("only points to another place", refused.Message);
        Assert.Equal(before, target.GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
        Assert.Empty(target.EnumerateFileSystemInfos());
    }

    [Fact]
    public void Everybody_may_see_that_an_identity_exists_and_nothing_more()
    {
        _files.Prepare();

        _files.WriteIdentity("sample"u8.ToArray());
        _files.WriteIdentity("sample again"u8.ToArray());
        _files.GiveNewFilesToAdministrators();
        _files.Prepare();

        Assert.Equal(FileSystemRights.ReadAttributes | FileSystemRights.Synchronize, RightsOf(Users, _files.IdentityFile));
        Assert.Equal("sample again", File.ReadAllText(_files.IdentityFile));
    }

    [Fact]
    public void Files_of_this_user_are_given_to_all_administrators()
    {
        _files.Prepare();
        File.WriteAllText(_files.VaultFile, "sample");
        GiveTo(BrokerPipe.OwnAccount, _files.VaultFile);

        _files.GiveNewFilesToAdministrators();

        Assert.Equal(
            Administrators,
            new FileInfo(_files.VaultFile).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)));
    }

    [Fact]
    public void A_vault_that_stays_is_closed_to_the_account_of_the_service()
    {
        _files.Prepare();
        _files.WriteAllowedUsers("sample"u8.ToArray());
        _files.WriteIdentity("sample"u8.ToArray());
        StoreVault();

        _files.Retire(keepData: true);

        Assert.False(File.Exists(_files.AllowedUsersFile));
        Assert.All(
            [_files.VaultFile, _files.IdentityFile],
            file => Assert.Equal([Administrators, LocalSystem, Owner], AccountsIn(new FileInfo(file))));

        _files.Prepare();
        Assert.Contains(ServiceFiles.Service, AccountsIn(new FileInfo(_files.VaultFile)));
    }

    [Fact]
    public void Nothing_stays_when_the_vault_goes()
    {
        _files.Prepare();
        File.WriteAllText(_files.VaultFile, "sample");

        _files.Retire(keepData: false);
        _files.Retire(keepData: false);

        Assert.False(Directory.Exists(Settings));
    }

    [Fact]
    public void Without_its_folder_no_vault_is_written()
    {
        var refused = Assert.Throws<CommandException>(_files.RequireData);

        Assert.Contains("service install", refused.Message);
    }

    private void StoreVault()
    {
        File.WriteAllText(_files.VaultFile, "sample");
        _files.GiveNewFilesToAdministrators();
    }

    private static List<SecurityIdentifier> AccountsIn(FileSystemInfo entry) =>
        [.. Rules(entry).Select(rule => (SecurityIdentifier)rule.IdentityReference).Distinct().OrderBy(Order)];

    private static int Order(SecurityIdentifier account) => account switch
    {
        _ when account == Administrators => 0,
        _ when account == LocalSystem => 1,
        _ when account == Owner => 2,
        _ => 3,
    };

    private static FileSystemRights RightsOf(SecurityIdentifier account, string file) => RightsOf(account, new FileInfo(file));

    private static FileSystemRights RightsOf(SecurityIdentifier account, FileSystemInfo entry) =>
        Rules(entry).Where(rule => rule.IdentityReference == account)
            .Aggregate(default(FileSystemRights), (rights, rule) => rights | rule.FileSystemRights);

    private static IEnumerable<FileSystemAccessRule> Rules(FileSystemInfo entry)
    {
        FileSystemSecurity security = entry is DirectoryInfo folder
            ? folder.GetAccessControl(AccessControlSections.Access)
            : ((FileInfo)entry).GetAccessControl(AccessControlSections.Access);
        return security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<FileSystemAccessRule>();
    }

    private static void Allow(SecurityIdentifier account, string path) => Change(path, security =>
        security.AddAccessRule(new FileSystemAccessRule(account, FileSystemRights.Modify, AccessControlType.Allow)));

    private static void GiveTo(SecurityIdentifier account, string path) => Change(path, security => security.SetOwner(account));

    private static void Change(string path, Action<FileSystemSecurity> change)
    {
        if (Directory.Exists(path))
        {
            var folder = new DirectoryInfo(path);
            var security = folder.GetAccessControl();
            change(security);
            folder.SetAccessControl(security);
        }
        else
        {
            var file = new FileInfo(path);
            var security = file.GetAccessControl();
            change(security);
            file.SetAccessControl(security);
        }
    }
}
