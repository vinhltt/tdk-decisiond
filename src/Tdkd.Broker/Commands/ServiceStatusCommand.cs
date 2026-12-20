using System.CommandLine;
using Tdkd.Broker.Platform;
using Tdkd.Broker.Platform.Windows;
using Tdkd.Contracts;

namespace Tdkd.Broker.Commands;

internal static class ServiceStatusCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var command = new DocumentedCommand(
            "status",
            "Show whether the broker service is installed and running",
            """
            Needs no administrator rights. Whether the service protects your keys from your own programs also depends on what
            your account may do; 'tdkd status' shows that.
            """);
        command.SetAction(parsed =>
        {
            var service = environment().Service();
            Show(service, service.ReadState(), parsed.InvocationConfiguration.Output);
            return ExitCodes.Success;
        });
        return command;
    }

    private static void Show(IServiceManager service, ServiceState state, TextWriter output)
    {
        if (!state.IsInstalled)
        {
            output.WriteLine("The broker service is not installed. To install it:");
            output.WriteLine($"  {ServicePlatform.AdministratorCommand("service install")}");
            if (OperatingSystem.IsWindows() && !WindowsServiceManager.HasPrograms)
            {
                output.WriteLine(WindowsServiceManager.InstallPrograms);
            }

            return;
        }

        output.WriteLine("Installed:           yes");
        output.WriteLine($"Running:             {(state.IsRunning ? "yes" : state.HasFailed ? "no, it failed" : "no")}");
        output.WriteLine($"Starts with system:  {(state.StartsWithSystem ? "yes" : "no")}");
        output.WriteLine($"Vault opens with:    {Describe(state.Identity)}");
        output.WriteLine($"Users:               {(state.Users.Count == 0 ? "nobody" : string.Join(", ", state.Users))}");
        if (state.Identity == IdentityProtection.None)
        {
            output.WriteLine("To store the first key:");
            output.WriteLine($"  {ServicePlatform.AdministratorCommand("provision --profile <name> --provider <provider>")}");
        }
        else if (!state.IsRunning)
        {
            output.WriteLine("To see why it does not run, and to start it:");
            output.WriteLine($"  {service.LogCommand}");
            output.WriteLine($"  {service.RestartCommand}");
        }
    }

    private static string Describe(IdentityProtection identity) => identity switch
    {
        IdentityProtection.Encrypted => "an identity that is encrypted with a key of this machine",
        IdentityProtection.FilePermissions => "an identity in a file that only the service can read",
        _ => "nothing yet, because no key was stored",
    };
}
