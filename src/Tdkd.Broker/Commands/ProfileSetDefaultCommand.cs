using System.CommandLine;
using Tdkd.Contracts;

namespace Tdkd.Broker.Commands;

internal static class ProfileSetDefaultCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var profile = new Argument<string>("profile")
        {
            Description = "Profile to use when nothing else names one",
        };

        var command = new DocumentedCommand(
            "set-default",
            "Choose the profile that tdkd uses when nothing else names one",
            """
            tdkd takes the profile from the first of these that names one: --profile, TDKD_PROFILE, the directories set
            with 'profile bind', the file .agents/.tdkd.json of the project, and then this default.

            The default is stored in config.json. It holds no secret, so no passphrase is asked.
            """)
        {
            profile,
        };
        command.SetAction(parsed =>
        {
            var name = ProfileBindCommand.RequireName(parsed.GetRequiredValue(profile));
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();

            UserConfigFile.Load(surroundings.Paths.ConfigFile).SetDefaultProfile(name);
            parsed.InvocationConfiguration.Output.WriteLine($"{name} is now the default profile.");
            parsed.InvocationConfiguration.Output.WriteLine(ProfileBindCommand.ProfileNotChecked);
            return ExitCodes.Success;
        });
        return command;
    }
}
