using Tdkd.Broker.Terminal;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Commands;

/// <summary>What every command does before it ties a key to a declared endpoint.</summary>
internal static class EndpointKeys
{
    /// <summary>
    /// Returns at once for an https origin. For plain http it explains who can get the key, and goes on only after an explicit
    /// yes.
    /// </summary>
    /// <exception cref="CommandException">No key may go to this origin.</exception>
    /// <exception cref="OperationCanceledException">The user did not agree.</exception>
    public static void RequireConsentToSendKey(this IUserTerminal terminal, UpstreamOrigin origin)
    {
        if (origin.KeyProblem is { } problem)
        {
            throw new CommandException($"{problem}. To change the address of an endpoint, remove it and add it again.");
        }

        if (origin.Uri.Scheme != Uri.UriSchemeHttp)
        {
            return;
        }

        terminal.WriteParagraph(
            $"Over plain http, the program that answers at {origin} gets the key, whatever program that is. While your server is "
            + "not running, any program on this machine can take its port, also one of another account. The broker service has "
            + "the same limit. With an https origin, the server has to prove itself first; --ca-file names the certificate "
            + "authority if it is your own.");
        terminal.RequireConsent("Use the key over http all the same?");
    }
}
