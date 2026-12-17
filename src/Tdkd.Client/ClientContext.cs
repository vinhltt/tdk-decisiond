using Tdkd.Client.Platform;
using Tdkd.Client.Protection;
using Tdkd.Client.Transport;
using Tdkd.Client.Update;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client;

/// <summary>Everything outside the program that the commands touch, so that a test can replace it.</summary>
internal sealed record ClientContext
{
    public required UserEnvironment User { get; init; }

    public required Func<string> CurrentDirectory { get; init; }

    public required Func<Stream> OpenStandardInput { get; init; }

    /// <summary>Where a broker may listen, in the order to try.</summary>
    public required IReadOnlyList<BrokerAddress> BrokerAddresses { get; init; }

    public required IBrokerTransport Transport { get; init; }

    public required IHostInspector Host { get; init; }

    public required IUpdateCheck Updates { get; init; }

    /// <summary>Waits between two attempts.</summary>
    public required Func<TimeSpan, CancellationToken, Task> Delay { get; init; }

    public static ClientContext ForThisProcess()
    {
        var user = UserEnvironment.Current;
        var (transport, host) = ForThisSystem();
        return new ClientContext
        {
            User = user,
            CurrentDirectory = () => Environment.CurrentDirectory,
            OpenStandardInput = Console.OpenStandardInput,
            BrokerAddresses = BrokerAddress.Candidates(user),
            Transport = transport,
            Host = host,
            Updates = new ReleaseUpdateCheck(),
            Delay = Task.Delay,
        };
    }

    private static (IBrokerTransport Transport, IHostInspector Host) ForThisSystem()
    {
        if (OperatingSystem.IsWindows())
        {
            return (NamedPipeTransport.ForThisUser(), new WindowsHostInspector());
        }

        var system = new UnixSystem();
        var trust = new BrokerTrust(system.UserId, system.ReadAccounts().FindUserId(BrokerAddress.ServiceAccount));
        return (new UnixSocketTransport(trust), new UnixHostInspector(system));
    }
}
