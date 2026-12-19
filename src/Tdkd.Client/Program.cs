using Tdkd;
using Tdkd.Client;

if (OperatingSystem.IsWindows())
{
    WindowsLibraries.LoadOnlyFromSystemFolder();
}

return ClientCommandLine.Run(args, Console.Out, Console.Error);
