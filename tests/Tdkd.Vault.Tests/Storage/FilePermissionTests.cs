using System.Runtime.Versioning;
using Tdkd.Vault.Storage;
using static Tdkd.Vault.Tests.VaultSandbox;

namespace Tdkd.Vault.Tests.Storage;

[UnsupportedOSPlatform("windows")]
public sealed class FilePermissionTests : IDisposable
{
    private const UnixFileMode PrivateFile = UnixFileMode.UserRead | UnixFileMode.UserWrite;
    private const UnixFileMode PrivateDirectory = PrivateFile | UnixFileMode.UserExecute;
    private const UnixFileMode Public = UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private readonly VaultSandbox _sandbox = new();

    public FilePermissionTests() =>
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows uses the access list of the user profile");

    private VaultFiles Files => _sandbox.Files;

    private string[] AllFiles => [Files.VaultFile, Files.IdentityFile, Files.LockFile, Files.GenerationFile];

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void Only_the_owner_can_read_the_files_and_their_directories()
    {
        _sandbox.CreateVault();

        AssertPrivate();
    }

    [Fact]
    public void Wider_permissions_are_narrowed_by_the_next_write()
    {
        Directory.CreateDirectory(_sandbox.DataDirectory);
        Directory.CreateDirectory(_sandbox.StateDirectory);
        File.SetUnixFileMode(_sandbox.DataDirectory, PrivateDirectory | Public);
        File.SetUnixFileMode(_sandbox.StateDirectory, PrivateDirectory | Public);
        _sandbox.CreateVault();
        AssertPrivate();

        // As after copying the files from a backup, and with leftovers of an interrupted write.
        string[] replaced = [Files.VaultFile, Files.IdentityFile, Files.GenerationFile];
        foreach (var file in replaced)
        {
            File.WriteAllText(file + ".tmp", "SAMPLE");
            File.SetUnixFileMode(file + ".tmp", PrivateFile | Public);
            File.SetUnixFileMode(file, PrivateFile | Public);
        }

        using (var session = _sandbox.Store.Open(Passphrase))
        {
            session.ChangePassphrase(OtherPassphrase);
        }

        AssertPrivate();
    }

    /// <summary>Such a directory can be written to, but not opened to flush it.</summary>
    [Fact]
    public void A_file_whose_directory_cannot_be_flushed_is_replaced_but_not_confirmed()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Nothing keeps root out");
        Directory.CreateDirectory(_sandbox.DataDirectory);
        var file = Path.Combine(_sandbox.DataDirectory, "sample");
        File.WriteAllText(file, "old");
        File.SetUnixFileMode(_sandbox.DataDirectory, UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            var failure = Assert.Throws<UnconfirmedWriteException>(() => Vault.Storage.PrivateFile.Replace(file, "new"u8));

            Assert.Contains(_sandbox.DataDirectory, failure.Message);
            Assert.Equal("new", File.ReadAllText(file));
        }
        finally
        {
            File.SetUnixFileMode(_sandbox.DataDirectory, PrivateDirectory);
        }
    }

    private void AssertPrivate()
    {
        Assert.All(AllFiles, file => Assert.Equal(PrivateFile, File.GetUnixFileMode(file)));
        Assert.Equal(PrivateDirectory, File.GetUnixFileMode(_sandbox.DataDirectory));
        Assert.Equal(PrivateDirectory, File.GetUnixFileMode(_sandbox.StateDirectory));
    }
}
