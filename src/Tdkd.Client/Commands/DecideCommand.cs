using System.CommandLine;

namespace Tdkd.Client.Commands;

internal static class DecideCommand
{
    public static Command Create()
    {
        var requestFile = new Option<string>("--request-file")
        {
            Description = "File with the request JSON; standard input is read when this is omitted",
            HelpName = "path",
        };
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();

        var command = new Command("decide", "Send one request as JSON, from standard input or a file, and print the answer as JSON")
        {
            requestFile,
            provider,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
