using System.Runtime.Versioning;
using System.Security.Cryptography;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;
using Tdkd.Vault.Storage;

namespace Tdkd.Broker.Platform.Linux;

/// <summary>Sets the broker up as a systemd service with an account of its own.</summary>
[SupportedOSPlatform("linux")]
internal sealed class SystemdServiceManager() : UnixServiceManager(ServicePaths.For(OsFamily.Linux))
{
    /// <summary>Exists when systemd runs the system, and not merely when it is installed.</summary>
    private const string SystemdMarker = "/run/systemd/system";

    private const string Systemctl = "systemctl";
    private const string SystemdCreds = "systemd-creds";

    /// <summary>Longer than the unit gives the service to stop and start again.</summary>
    private static readonly TimeSpan RestartLimit = TimeSpan.FromSeconds(75);

    public override string LogCommand => $"sudo journalctl --unit {SystemdUnit.Name} --lines 20";

    public override string RestartCommand => ServicePaths.RestartCommandFor(OsFamily.Linux);

    public override ServiceState ReadState()
    {
        string unit;
        try
        {
            unit = File.ReadAllText(SystemdUnit.FilePath);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return ServiceState.NotInstalled;
        }

        var properties = ReadProperties();
        var state = properties.GetValueOrDefault("ActiveState");
        return new ServiceState
        {
            IsInstalled = true,
            IsRunning = state == "active",
            HasFailed = state == "failed" || properties.GetValueOrDefault("SubState") == "auto-restart",
            StartsWithSystem = properties.GetValueOrDefault("UnitFileState") == "enabled",
            Identity = SystemdUnit.IdentityOf(unit),
            Exposure = FindExposure(),
            Users = AllowedNames(),
        };
    }

    public override void Restart()
    {
        // systemd does not start a service again that failed too often, unless it is told to forget that.
        SystemProgram.Run(Systemctl, ["reset-failed", SystemdUnit.Name]);
        var restarted = SystemProgram.Run(Systemctl, ["restart", SystemdUnit.Name], timeout: RestartLimit);

        // A unit whose condition is not met counts as a success, although nothing runs.
        if (!restarted.Succeeded || ReadProperties().GetValueOrDefault("ActiveState") != "active")
        {
            throw DidNotStart();
        }
    }

    public override void StoreIdentity(ReadOnlySpan<byte> identity)
    {
        var encrypted = TryEncrypt(identity);
        var (kept, outdated) = encrypted is null
            ? (ServiceIdentitySource.PlainFile, SystemdUnit.EncryptedIdentityFile)
            : (SystemdUnit.EncryptedIdentityFile, ServiceIdentitySource.PlainFile);
        using (ActAsService())
        {
            PrivateFile.Replace(DataFile(kept), encrypted ?? identity);
            File.Delete(DataFile(outdated));
        }

        // The unit says where the identity is.
        WriteUnit(InstalledProgram);
    }

    public override byte[] ReadIdentity()
    {
        byte[] encrypted;
        using (ActAsService())
        {
            if (File.Exists(DataFile(ServiceIdentitySource.PlainFile)))
            {
                return SecretFile.Read(DataFile(ServiceIdentitySource.PlainFile));
            }

            if (!File.Exists(DataFile(SystemdUnit.EncryptedIdentityFile)))
            {
                throw IdentityIsMissing();
            }

            encrypted = File.ReadAllBytes(DataFile(SystemdUnit.EncryptedIdentityFile));
        }

        var opened = Decrypt(encrypted);
        if (opened.Succeeded && opened.Output.Length > 0)
        {
            return opened.Output;
        }

        SecretBytes.Zero(opened.Output);
        throw new CommandException(
            "This machine cannot decrypt the identity that opens the vault of the service, for example because its security "
            + $"chip was reset or the disk came from another machine ({opened.Error}). {StartOver}",
            ExitCodes.InternalError);
    }

    protected override void RequireServiceSupport()
    {
        if (!Directory.Exists(SystemdMarker))
        {
            throw new CommandException(
                "systemd does not run this system, and the broker service needs it. Use 'tdkd-broker unlock' instead.");
        }
    }

    protected override UnixAccount? FindServiceAccount() => LinuxAccounts.Read().Find(BrokerAddress.ServiceAccount);

    protected override UnixAccount CreateServiceAccount()
    {
        SystemProgram.Require(
            "useradd", "--system", "--user-group", "--no-create-home", "--home-dir", "/nonexistent",
            "--shell", SystemProgram.Find("nologin") ?? "/bin/false", "--comment", "tdkd broker service",
            BrokerAddress.ServiceAccount);
        return FindServiceAccount() ?? throw new CommandException(
            $"The account {BrokerAddress.ServiceAccount} was created but cannot be found.", ExitCodes.InternalError);
    }

    protected override void DeleteServiceAccount() => SystemProgram.Require("userdel", BrokerAddress.ServiceAccount);

    protected override UnixAccount? FindUser(string name) =>
        LinuxAccounts.Read().Find(name) ?? AskDirectory(name)?.Find(name);

    protected override UnixAccount? FindUser(uint userId) =>
        LinuxAccounts.Read().Find(userId) ?? AskDirectory($"{userId}")?.Find(userId);

    protected override void InstallService(string program, UnixAccount account)
    {
        WriteUnit(program);
        SystemProgram.Require(Systemctl, "enable", SystemdUnit.Name);
        if (HasVault)
        {
            Restart();
        }
    }

    protected override void RemoveService()
    {
        if (!File.Exists(SystemdUnit.FilePath))
        {
            return;
        }

        string[] stop = ["disable", "--now", SystemdUnit.Name];
        var stopped = SystemProgram.Run(Systemctl, stop, timeout: RestartLimit);
        if (!stopped.Succeeded)
        {
            throw SystemProgram.Failed(Systemctl, stop, stopped);
        }

        File.Delete(SystemdUnit.FilePath);
        SystemProgram.Require(Systemctl, "daemon-reload");

        // Fails when there is nothing to forget.
        SystemProgram.Run(Systemctl, ["reset-failed", SystemdUnit.Name]);
    }

    /// <summary>
    /// Encrypts the identity with the security chip of the machine, when there is one, and a key of this installation, so
    /// that a copy of the files in the data folder does not open the vault.
    /// </summary>
    /// <returns>
    /// Null when this machine cannot do it: systemd is older than version 250, or finds no key to use. The result was
    /// decrypted once as a check, because one that does not open would lose the vault.
    /// </returns>
    private static byte[]? TryEncrypt(ReadOnlySpan<byte> identity)
    {
        if (SystemProgram.Find(SystemdCreds) is null)
        {
            return null;
        }

        // Bound to the security chip itself and to no measurement of the system. Some versions would otherwise bind it to the
        // state of Secure Boot, and the next firmware update would lose the vault.
        var encrypted = SystemProgram.Run(
            SystemdCreds, ["encrypt", $"--name={SystemdUnit.CredentialName}", "--tpm2-pcrs=", "-", "-"], identity);
        if (!encrypted.Succeeded || encrypted.Output.Length == 0)
        {
            return null;
        }

        var opened = Decrypt(encrypted.Output);
        try
        {
            return opened.Succeeded && CryptographicOperations.FixedTimeEquals(opened.Output, identity) ? encrypted.Output : null;
        }
        finally
        {
            SecretBytes.Zero(opened.Output);
        }
    }

    /// <returns>The output holds the identity, and the caller zeroes it.</returns>
    private static SystemProgramResult Decrypt(ReadOnlySpan<byte> encrypted) => SystemProgram.Run(
        SystemdCreds, ["decrypt", $"--name={SystemdUnit.CredentialName}", "--newline=no", "-", "-"], encrypted);

    private static Dictionary<string, string> ReadProperties()
    {
        if (!Directory.Exists(SystemdMarker))
        {
            return [];
        }

        // Anybody may ask, and the answer holds nothing but these states.
        var shown = SystemProgram.Run(
            Systemctl, ["show", SystemdUnit.Name, "--property=ActiveState,SubState,UnitFileState"]);
        return System.Text.Encoding.UTF8.GetString(shown.Output)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1]);
    }

    /// <summary>Users of a company network are not in the file of this machine, but this program of the system knows them.</summary>
    private static LinuxAccounts? AskDirectory(string user)
    {
        if (SystemProgram.Find("getent") is null)
        {
            return null;
        }

        var found = SystemProgram.Run("getent", ["passwd", "--", user]);
        return found.Succeeded ? new LinuxAccounts(System.Text.Encoding.UTF8.GetString(found.Output)) : null;
    }

    private void WriteUnit(string program)
    {
        var identity = File.Exists(DataFile(ServiceIdentitySource.PlainFile)) ? IdentityProtection.FilePermissions
            : File.Exists(DataFile(SystemdUnit.EncryptedIdentityFile)) ? IdentityProtection.Encrypted
            : IdentityProtection.None;
        WritePublicFile(
            SystemdUnit.FilePath, System.Text.Encoding.UTF8.GetBytes(SystemdUnit.Render(program, Paths, identity)));
        SystemProgram.Require(Systemctl, "daemon-reload");
    }
}
