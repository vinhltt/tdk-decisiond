using System.CommandLine;
using Tdkd.Broker.Platform;
using Tdkd.Contracts;

namespace Tdkd.Broker.Commands;

internal static class ServiceInstallCommand
{
    private static string WhatItNeeds => OperatingSystem.IsWindows()
        ? """
            That holds only while agents cannot become an administrator. Work with a standard account: a program of an
            administrator needs no more than a click on "Yes". 'tdkd status' tells you which one yours is.

            Only the users on a list reach the service. Without --user, that is the one who is logged on, or the list of an
            earlier installation. With --user, the list is replaced.
            """
        : """
            That holds only while agents cannot become an administrator. An account that may use sudo without a password, or
            that is in the group docker or lxd, can. 'tdkd status' tells you.

            Only the users on a list reach the service. Without --user, that is the one who runs this command with sudo, or
            the list of an earlier installation. With --user, the list is replaced.
            """;

    public static Command Create(Func<CommandEnvironment> environment)
    {
        var users = new Option<string[]>("--user")
        {
            Description = "User who may use the service; repeat for several",
            HelpName = "name",
        };

        var command = new DocumentedCommand(
            "install",
            "Install and start the broker service under its own account",
            $"""
            A broker that you unlock runs as you, and so does an agent, which can then do to it whatever you can. The service
            runs under an account of its own, so the system itself keeps your other programs away from its keys.

            {WhatItNeeds}

            The programs must be installed for the whole system first. Run this command again after such an installation
            changed, or to repair the service.

              {ServicePlatform.AdministratorCommand("service install")}
              {ServicePlatform.AdministratorCommand("service install --user sample-user")}
            """)
        {
            users,
        };
        command.SetAction(parsed =>
        {
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();
            var service = surroundings.Service();
            service.RequireAdministrator(surroundings.Program);
            service.Install(surroundings.Program, parsed.GetValue(users) ?? []);

            var output = parsed.InvocationConfiguration.Output;
            var state = service.ReadState();
            output.WriteLine(
                state.StartsWithSystem ? "Installed the broker service. It starts with the system." : "Installed the broker service.");
            output.WriteLine($"Users who may use it: {string.Join(", ", state.Users)}");
            if (state.IsRunning)
            {
                output.WriteLine("It is running.");
            }
            else
            {
                output.WriteLine("It has no key yet, so it does not run. Next:");
                output.WriteLine(
                    $"  {ServicePlatform.AdministratorCommand("provision --profile <name> --provider <provider>")}");
            }

            return ExitCodes.Success;
        });
        return command;
    }
}
