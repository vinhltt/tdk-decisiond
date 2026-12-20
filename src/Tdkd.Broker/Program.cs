using Tdkd.Broker;
using Tdkd.Broker.Hardening;
using Tdkd.Broker.Platform.Windows;

if (ProcessHardening.ApplyAtStartup(args) is { } exitCode)
{
    return exitCode;
}

return OperatingSystem.IsWindows() && WindowsServiceHost.IsStartedBy(args)
    ? WindowsServiceHost.Run(error => BrokerCommandLine.Run(args, TextWriter.Null, error))
    : BrokerCommandLine.Run(args, Console.Out, Console.Error);
