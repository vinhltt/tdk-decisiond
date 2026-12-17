using System.CommandLine;
using System.Runtime.InteropServices;
using Tdkd.Broker.Update;

namespace Tdkd.Broker.Commands;

internal static class UpdateCommand
{
    private static readonly PosixSignal[] StopSignals = [PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP];

    public static Command Create() => Create(UpdateEnvironment.ForProcess);

    /// <param name="environment">Called when the command runs, so that building the command tree touches nothing.</param>
    public static Command Create(Func<UpdateEnvironment> environment)
    {
        var version = new Option<string>("--version")
        {
            Description = "Version to install instead of the newest one, for example 1.0.0",
            HelpName = "version",
        };
        var force = new Option<bool>("--force")
        {
            Description = "Install even when this version is already installed",
        };

        var command = new Command("update", "Download, verify and install a release; replaces both programs")
        {
            version,
            force,
        };
        command.SetAction(async (parsed, _) =>
        {
            using var stop = new CancellationTokenSource();
            var signals = StopSignals.Select(signal => PosixSignalRegistration.Create(signal, context =>
            {
                // The command ends on its own after it removed its files, or finishes when the programs are being replaced.
                context.Cancel = true;
                stop.Cancel();
            })).ToList();
            try
            {
                var options = new UpdateOptions(parsed.GetValue(version), parsed.GetValue(force));
                return await UpdateFlow.RunAsync(options, environment(), stop.Token);
            }
            catch (UpdateException exception)
            {
                parsed.InvocationConfiguration.Error.WriteLine($"tdkd-broker: {exception.Message}");
                return exception.ExitCode;
            }
            finally
            {
                signals.ForEach(signal => signal.Dispose());
            }
        });
        return command;
    }
}
