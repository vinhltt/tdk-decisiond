using Tdkd;
using Tdkd.Client;

#if !SECURITY_CONTROL
if (OperatingSystem.IsWindows())
{
    WindowsLibraries.LoadOnlyFromSystemFolder();
}
#endif

return ClientCommandLine.Run(args, Console.Out, Console.Error);
