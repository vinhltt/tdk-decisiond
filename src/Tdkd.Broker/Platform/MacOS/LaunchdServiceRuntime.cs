using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault.Storage;

namespace Tdkd.Broker.Platform.MacOS;

/// <summary>The broker while launchd runs it.</summary>
[SupportedOSPlatform("macos")]
internal sealed class LaunchdServiceRuntime() : UnixServiceRuntime(OsFamily.MacOS, "launchd")
{
    /// <summary>A service that fails at every start writes a line each time, and nobody empties the log.</summary>
    private const int MaxLogBytes = 1024 * 1024;

    public override IIdentitySource Identity => new ServiceIdentitySource(ReadIdentity);

    /// <summary>launchd has no such message, so the number of this process goes where everybody can read it.</summary>
    /// <remarks>launchd ends the service with a signal, so there is no call to wait for.</remarks>
    public override void ReportServing(Action stop)
    {
        var file = Path.Combine(Paths.RuntimeDirectory, LaunchdJob.ServingFile);
        PrivateFile.Replace(file, Encoding.ASCII.GetBytes(Environment.ProcessId.ToString(CultureInfo.InvariantCulture)));
        File.SetUnixFileMode(
            file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
    }

    protected override UnixAccount? FindServiceAccount() => MacAccounts.Find(BrokerAddress.ServiceAccount);

    protected override bool TryAdmit(string socketPath, IEnumerable<uint> users) => MacAccessList.TryAdmit(socketPath, users);

    private byte[] ReadIdentity()
    {
        ShortenLog(Path.Combine(Paths.DataDirectory, LaunchdJob.LogFile));
        var file = Path.Combine(Paths.DataDirectory, ServiceIdentitySource.PlainFile);
        try
        {
            return SecretFile.Read(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new CommandException(
                $"The identity that opens the vault cannot be read from {file}", ExitCodes.UnsafeEnvironment);
        }
    }

    /// <summary>launchd opened the file for appending, so it goes on at the new end.</summary>
    internal static void ShortenLog(string path)
    {
        var log = new FileInfo(path);
        if (log.Exists && log.Length > MaxLogBytes)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
            stream.SetLength(0);
        }
    }
}
