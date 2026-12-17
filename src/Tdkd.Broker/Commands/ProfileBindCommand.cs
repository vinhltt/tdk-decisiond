using System.CommandLine;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Commands;

internal static class ProfileBindCommand
{
    /// <summary>Said by the commands that only change <c>config.json</c> and so never open the vault.</summary>
    public static readonly string ProfileNotChecked =
        "This command does not open the vault, so it cannot tell whether that profile exists. To see the profiles:"
        + $"{Environment.NewLine}  tdkd-broker profile list";

    public static Command Create(Func<CommandEnvironment> environment)
    {
        var path = new Argument<string>("path")
        {
            Description = "Directory that uses the profile",
        };
        var profile = new Argument<string>("profile")
        {
            Description = "Profile to use there",
        };

        var command = new DocumentedCommand(
            "bind",
            "Use a profile by default inside a directory",
            """
            When tdkd runs in this directory or below it, it uses this profile unless --profile or TDKD_PROFILE names
            another one. The entry is stored in config.json. It holds no secret, so no passphrase is asked.

            If directories with an entry lie inside each other, the innermost one counts. Running the command again for
            the same directory replaces its entry.

              tdkd-broker profile bind ~/work/sample sample-dev
              tdkd-broker profile bind . sample-dev
            """)
        {
            path,
            profile,
        };
        command.SetAction(parsed =>
        {
            var name = RequireName(parsed.GetRequiredValue(profile));
            var directory = Normalize(parsed.GetRequiredValue(path));
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();

            var output = parsed.InvocationConfiguration.Output;
            UserConfigFile.Load(surroundings.Paths.ConfigFile).MapProject(directory, name);
            output.WriteLine($"{VisibleText.Of(directory)} now uses profile {name}.");
            output.WriteLine(ProfileNotChecked);
            return ExitCodes.Success;
        });
        return command;
    }

    public static string RequireName(string profile) => EntryName.IsValid(profile)
        ? profile
        : throw new CommandException($"That is not a valid profile name. A name has {EntryName.Rule}.");

    private static string Normalize(string path)
    {
        // An empty path would mean the current directory, which nobody asked for.
        var directory = path.Length == 0 ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return Directory.Exists(directory)
            ? directory
            : throw new CommandException("There is no directory at that path.");
    }
}
