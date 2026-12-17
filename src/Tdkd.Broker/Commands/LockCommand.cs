using System.CommandLine;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Commands;

internal static class LockCommand
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public static Command Create() => Create(() => UserEnvironment.Current);

    /// <param name="user">Called when the command runs; decides which socket is the user's.</param>
    public static Command Create(Func<UserEnvironment> user)
    {
        var command = new Command("lock", "Wipe the keys and stop the running broker");
        command.SetAction(async (parsed, _) =>
        {
            var socketPath = BrokerAddress.ForUser(user()).Location;
            var (exitCode, message) = await RunAsync(socketPath);
            (exitCode == ExitCodes.Success ? parsed.InvocationConfiguration.Output : parsed.InvocationConfiguration.Error)
                .WriteLine(exitCode == ExitCodes.Success ? message : $"tdkd-broker: {message}");
            return exitCode;
        });
        return command;
    }

    private static async Task<(int ExitCode, string Message)> RunAsync(string socketPath)
    {
        var listener = await RunningBroker.FindAsync(socketPath, Timeout);
        switch (listener.Kind)
        {
            case ListenerKind.None:
                return (ExitCodes.Success, "The broker is not running, so it holds no keys.");

            case ListenerKind.Stranger:
                return (ExitCodes.InternalError,
                    "Something that is not tdkd-broker listens on the broker socket. If a broker of yours still runs, it "
                    + "cannot be reached this way; end its process to wipe its keys.");

            default:
                var stopped = await RunningBroker.LockAsync(socketPath, Timeout)
                    && await RunningBroker.WaitUntilFreeAsync(socketPath, Timeout);
                return stopped
                    ? (ExitCodes.Success, "Locked: the keys are wiped and the broker has stopped.")
                    : (ExitCodes.InternalError, "The broker did not stop when asked. End its process to wipe its keys.");
        }
    }
}
