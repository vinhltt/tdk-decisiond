using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Platform;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>
/// A system with a broker service whose folders are in a temporary directory. The vault in them is real. It also checks that
/// a command takes the rights of the service exactly while it touches the service's files.
/// </summary>
internal sealed class FakeServiceManager(string directory) : IServiceManager
{
    private byte[]? _identity;
    private int _actingAsService;

    public ServicePaths Paths { get; } = new(
        Path.Combine(directory, "settings"), Path.Combine(directory, "data"), Path.Combine(directory, "run"));

    public string LogCommand => "sample-log";

    public string RestartCommand => "sample-restart";

    public bool IsAdministrator { get; set; } = true;

    /// <summary>The program that may use the rights of an administrator, or null when it does not matter.</summary>
    public string? TrustedProgram { get; set; }

    public bool HasVault => File.Exists(VaultFile);

    public string VaultFile => Path.Combine(Paths.DataDirectory, VaultStore.FileName);

    public ServiceState State { get; set; } = ServiceState.NotInstalled;

    /// <summary>What was done to the service, in order.</summary>
    public List<string> Actions { get; } = [];

    /// <summary>Makes the next restart or the storing of the identity fail.</summary>
    public CommandException? Failure { get; set; }

    public IdentityProtection StoredWith { get; set; } = IdentityProtection.Encrypted;

    /// <summary>Why nobody can tell the state, or null when it is known.</summary>
    public Exception? StateFailure { get; set; }

    public ServiceState ReadState() => StateFailure is null ? State : throw StateFailure;

    public void RequireTrustedProgram(string program)
    {
        if (TrustedProgram is not null && program != TrustedProgram)
        {
            throw new CommandException($"sample distrusts {program}");
        }
    }

    public FakeServiceManager Installed()
    {
        State = new ServiceState { IsInstalled = true, StartsWithSystem = true, Users = ["sample"] };
        return this;
    }

    public void Install(string program, IReadOnlyList<string> users)
    {
        Actions.Add($"install {program} [{string.Join(", ", users)}]");
        Installed();
    }

    public void Uninstall(bool keepVault)
    {
        Actions.Add($"uninstall, vault {(keepVault ? "kept" : "deleted")}");
        State = ServiceState.NotInstalled;
    }

    public void Restart()
    {
        Assert.Equal(0, _actingAsService);
        if (Failure is not null)
        {
            throw Failure;
        }

        Actions.Add("restart");
        State = State with { IsRunning = true, HasFailed = false };
    }

    public IDisposable ActAsService()
    {
        Assert.Equal(0, _actingAsService);
        _actingAsService++;
        return new Rights(this);
    }

    public void StoreIdentity(ReadOnlySpan<byte> identity)
    {
        Assert.Equal(0, _actingAsService);
        if (Failure is not null)
        {
            throw Failure;
        }

        _identity = identity.ToArray();
        State = State with { Identity = StoredWith };
        Actions.Add("store identity");
    }

    public byte[] ReadIdentity()
    {
        Assert.Equal(0, _actingAsService);
        return SecretBytes.Copy(_identity);
    }

    /// <summary>Looks into the vault the way the service does when it starts.</summary>
    public T Read<T>(Func<VaultPayload, T> read)
    {
        using var session = LocalVault.ForService(Paths).OpenWithIdentity(_identity);
        return read(session.Payload);
    }

    private sealed class Rights(FakeServiceManager owner) : IDisposable
    {
        public void Dispose() => owner._actingAsService--;
    }
}
