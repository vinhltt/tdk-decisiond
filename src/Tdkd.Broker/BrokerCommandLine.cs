using System.CommandLine;
using System.CommandLine.Parsing;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;

namespace Tdkd.Broker;

/// <summary>The <c>tdkd-broker</c> command tree and the rules that turn its outcome into an exit code.</summary>
internal static class BrokerCommandLine
{
    private const string Hidden = "<hidden>";

    // An argument that starts with "@" must stay an argument; by default it would name a file of more arguments.
    private static readonly ParserConfiguration Parser = new() { ResponseFileTokenReplacer = null };

    public static RootCommand CreateRoot() =>
        new("Keep provider keys and add them to requests that tdkd sends. Only you run this program; agents run tdkd.")
        {
            SetupCommand.Create(),
            UnlockCommand.Create(),
            LockCommand.Create(),
            RecoverCommand.Create(),
            UpdateCommand.Create(),
            ProvisionCommand.Create(),
            new Command("key", "Manage the keys in the vault")
            {
                KeyAddCommand.Create(),
                KeyRemoveCommand.Create(),
                KeyListCommand.Create(),
                KeyCompareCommand.Create(),
            },
            new Command("endpoint", "Manage your own endpoints")
            {
                EndpointAddCommand.Create(),
                EndpointRemoveCommand.Create(),
                EndpointListCommand.Create(),
            },
            new Command("model", "Manage which models a profile may use")
            {
                ModelAllowCommand.Create(),
                ModelRemoveCommand.Create(),
                ModelListCommand.Create(),
            },
            new Command("budget", "Manage daily limits")
            {
                BudgetSetCommand.Create(),
            },
            new Command("profile", "Manage profiles")
            {
                ProfileAddCommand.Create(),
                ProfileRemoveCommand.Create(),
                ProfileListCommand.Create(),
                ProfileBindCommand.Create(),
            },
            new Command("vault", "Repair the vault")
            {
                VaultAcceptRollbackCommand.Create(),
            },
            new Command("service", "Run the broker as a service under its own account")
            {
                ServiceInstallCommand.Create(),
                ServiceUninstallCommand.Create(),
                ServiceStatusCommand.Create(),
            },
        };

    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        try
        {
            var parsed = CreateRoot().Parse(args, Parser);
            if (parsed.Errors.Count > 0)
            {
                return ReportUsage(parsed, error);
            }

            return parsed.Invoke(new InvocationConfiguration
            {
                Output = output,
                Error = error,
                EnableDefaultExceptionHandler = false,
                // The daemon handles signals itself, because it has to wipe the keys first.
                ProcessTerminationTimeout = null,
            });
        }
        catch (Exception exception)
        {
            var (exitCode, message) = BrokerFailure.Describe(exception);
            error.WriteLine($"tdkd-broker: {message}");
            return exitCode;
        }
    }

    private static int ReportUsage(ParseResult parsed, TextWriter error)
    {
        foreach (var problem in parsed.Errors)
        {
            error.WriteLine($"tdkd-broker: {HideArguments(problem.Message, parsed)}");
        }

        error.WriteLine("Run 'tdkd-broker --help' to see the commands. Keys and passphrases are typed at a prompt.");
        return ExitCodes.InvalidUsage;
    }

    /// <summary>
    /// Removes what the user typed from a parser message. Someone may have pasted a key as an argument, and repeating it
    /// would put it into a transcript or a log.
    /// </summary>
    private static string HideArguments(string message, ParseResult parsed) =>
        parsed.Tokens
            .Where(token => token.Type == TokenType.Argument && token.Value.Length > 0)
            .Select(token => token.Value)
            .Concat(parsed.UnmatchedTokens.Where(value => value.Length > 0))
            .OrderByDescending(value => value.Length)
            .Aggregate(message, (text, value) => text.Replace($"'{value}'", $"'{Hidden}'", StringComparison.Ordinal));
}
