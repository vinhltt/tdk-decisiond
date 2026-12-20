using System.Runtime.InteropServices;
using Tdkd;
using Tdkd.Client;
using Tdkd.Contracts;

#if !SECURITY_CONTROL
if (OperatingSystem.IsWindows())
{
    WindowsLibraries.LoadOnlyFromSystemFolder();
}
#endif

using var interrupt = StopSignal.Handle(PosixSignal.SIGINT, ExitCodes.Interrupted, Console.Error);
using var termination = StopSignal.Handle(PosixSignal.SIGTERM, ExitCodes.Terminated, Console.Error);

return ClientCommandLine.Run(args, Console.Out, Console.Error);
