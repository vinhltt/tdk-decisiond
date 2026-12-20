using System.CommandLine;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Commands;

internal static class LockCommand
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    public static Command Create() => Create(() => UserEnvironment.Current);

    /// <param name="user">Called when the command runs; decides which broker is the user's.</param>
    /// <param name="timeout">How long the broker gets to answer.</param>
    public static Command Create(Func<UserEnvironment> user, TimeSpan? timeout = null)
    {
        var command = new Command("lock", "Wipe the keys and stop the running broker");
        command.SetAction(async (parsed, _) =>
        {
            var (exitCode, message) = await RunAsync(user(), timeout ?? DefaultTimeout);
            (exitCode == ExitCodes.Success ? parsed.InvocationConfiguration.Output : parsed.InvocationConfiguration.Error)
                .WriteLine(exitCode == ExitCodes.Success ? message : $"tdkd-broker: {message}");
            return exitCode;
        });
        return command;
    }

    /// <remarks>
    /// A broker can be at another address, for example when XDG_RUNTIME_DIR had another value at unlock. So the messages speak
    /// about the address that was asked, and never claim that no broker holds keys.
    /// </remarks>
    private static async Task<(int ExitCode, string Message)> RunAsync(UserEnvironment user, TimeSpan timeout)
    {
        var channel = BrokerChannel.ForUser(user);
        var address = BrokerAddress.ForUser(user).Location;
        var listener = await RunningBroker.FindAsync(channel, timeout);
        switch (listener.Kind)
        {
            case ListenerKind.None:
                return (ExitCodes.Success,
                    $"No broker answers at {address}, so nothing was locked.{RunningBroker.DoubtAbout(channel)}");

            case ListenerKind.Silent:
                var reason = listener.Problem is null ? "" : $" ({listener.Problem})";
                return (ExitCodes.InternalError,
                    $"Nothing was locked: what is at {address} does not answer{reason}. It is not tdkd-broker, or it is a broker "
                    + $"of yours that hangs and still holds its keys. {RunningBroker.HowToEnd}");

            case ListenerKind.Stranger:
                return (ExitCodes.InternalError,
                    $"Nothing was locked: something that is not tdkd-broker listens at {address}. If a broker of yours still "
                    + $"runs, it cannot be reached this way. {RunningBroker.HowToEnd}");

            default:
                return await RunningBroker.StopAsync(channel, timeout) switch
                {
                    StopOutcome.Stopped => (ExitCodes.Success, "Locked: the keys are wiped and the broker has stopped."),
                    StopOutcome.Unconfirmed => (ExitCodes.Success,
                        $"No broker answers at {address} any more, but it did not confirm that its keys are wiped."
                        + RunningBroker.DoubtAbout(channel)),
                    _ => (ExitCodes.InternalError, $"The broker did not stop when asked. {RunningBroker.HowToEnd}"),
                };
        }
    }
}
