using System.CommandLine;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Commands;

internal static class EndpointAddCommand
{
    public static Command Create()
    {
        var name = new Argument<string>("name")
        {
            Description = "Name agents use for the endpoint; may not equal a built-in provider",
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that gets the endpoint",
            HelpName = "name",
            Required = true,
        };
        var origin = new Option<string>("--origin")
        {
            Description = "Scheme, host and port, for example https://gateway.sample.example",
            HelpName = "url",
            Required = true,
        };
        var format = new Option<string>("--format")
        {
            Description = "Wire format the endpoint speaks",
            Required = true,
        };
        format.AcceptOnlyFromAmong([.. Enum.GetValues<WireFormat>().Select(WireFormats.NameOf)]);
        var authHeader = new Option<string>("--auth-header")
        {
            Description = "Header that carries the key, for example x-api-key",
            HelpName = "header",
            Required = true,
        };
        var caFile = new Option<string>("--ca-file")
        {
            Description = "PEM file with a private CA certificate; its content is copied into the vault",
            HelpName = "pem",
        };

        var command = new Command("add", "Declare an endpoint and bind a key to it; the key is typed at a prompt")
        {
            name,
            profile,
            origin,
            format,
            authHeader,
            caFile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
