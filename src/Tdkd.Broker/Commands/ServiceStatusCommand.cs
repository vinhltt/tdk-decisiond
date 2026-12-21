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
        output.WriteLine($"Vault opens with:    {Describe(state)}");
        output.WriteLine($"Users:               {DescribeUsers(state)}");
        if (state.Exposure is { } exposure)
        {
            output.WriteLine($"warning: accounts other than root and the service can read {exposure.Path}, and what opens the vault is there.");
            output.WriteLine("If the service has keys already, replace them at their providers. To close it:");
            output.WriteLine($"  {exposure.Remedy}");
        }

        if (state.UsersNotRead is { } problem)
        {
            output.WriteLine($"The list of users could not be read: {problem}");
        }

        if (state.NotExamined is { } reason)
        {
            output.WriteLine($"It could not be examined whether other accounts can read what opens the vault: {reason}");
        }

        if (!service.IsAdministrator && (state.UsersNotRead ?? state.NotExamined) is not null)
        {
            output.WriteLine("To find out:");
            output.WriteLine($"  {ServicePlatform.AdministratorCommand("service status")}");
        }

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

    private static string DescribeUsers(ServiceState state) =>
        state.UsersNotRead is not null ? "not known"
        : state.Users.Count == 0 ? "nobody"
        : string.Join(", ", state.Users);

    private static string Describe(ServiceState state) => state.Identity switch
    {
        IdentityProtection.Encrypted => "an identity that is encrypted with a key of this machine",
        IdentityProtection.FilePermissions when state.Exposure is not null => "an identity in a file that others can read",
        IdentityProtection.FilePermissions when state.NotExamined is not null => "an identity in a file of the service",
        IdentityProtection.FilePermissions => "an identity in a file that only the service can read",
        _ => "nothing yet, because no key was stored",
    };
}
