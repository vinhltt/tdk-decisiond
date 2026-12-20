using System.CommandLine;
using Tdkd.Broker.Platform;
using Tdkd.Contracts;

namespace Tdkd.Broker.Commands;

internal static class ServiceUninstallCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var command = new DocumentedCommand(
            "uninstall",
            "Stop the broker service and remove everything it installed",
            """
            Removes the service, its account and the list of its users. The programs stay.

            If the service has a vault, you are asked whether to delete it. A vault that stays belongs to the administrator
            from then on, and 'service install' takes it over again. Only this machine may be able to open it.
            """);
        command.SetAction(parsed =>
        {
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();
            var service = surroundings.Service();
            service.RequireAdministrator(surroundings.Program);
            var output = parsed.InvocationConfiguration.Output;
            var hasVault = service.HasVault;
            var keepVault = false;
            if (hasVault)
            {
                terminal.WriteParagraph(KeyText.RemovalDoesNotRevoke);
                keepVault = !terminal.Ask("Delete the vault of the service with all its keys too?", onEnter: false);
            }

            service.Uninstall(keepVault);
            output.WriteLine("Removed the broker service and its account.");
            if (hasVault)
            {
                output.WriteLine(keepVault
                    ? $"Its vault is still in {service.Paths.DataDirectory}, where only an administrator can read it. To use it "
                        + $"again:{Environment.NewLine}  {ServicePlatform.AdministratorCommand("service install")}"
                    : "Its vault is deleted.");
            }

            return ExitCodes.Success;
        });
        return command;
    }
}
