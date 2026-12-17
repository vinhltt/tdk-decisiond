using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class KeyAddCommand
{
    public static Command Create()
    {
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that gets the key",
            HelpName = "name",
            Required = true,
        };
        var provider = new Option<string>("--provider")
        {
            Description = "Built-in provider the key belongs to",
            HelpName = "name",
            Required = true,
        };
        var source = new Option<string>("--source")
        {
            Description = "Where the key comes from at unlock",
            DefaultValueFactory = _ => "local-vault",
        };
        source.AcceptOnlyFromAmong("local-vault", "env", "exec");
        var keyVariable = new Option<string>("--key-env")
        {
            Description = "With --source env: the environment variable that holds the key at unlock",
            HelpName = "variable",
        };
        var passedVariables = new Option<string[]>("--pass-env")
        {
            Description = "With --source exec: environment variable the helper may see; repeat for several",
            HelpName = "variable",
        };
        var accountId = new Option<string>("--account-id")
        {
            Description = "Account id, for a provider whose address contains one",
            HelpName = "id",
        };
        var helper = new Argument<string[]>("helper")
        {
            Description = "With --source exec: absolute path of the helper and its arguments, after --",
            Arity = ArgumentArity.ZeroOrMore,
        };

        var command = new Command("add", "Bind a key to a provider; the key is typed at a prompt, never passed as an argument")
        {
            profile,
            provider,
            source,
            keyVariable,
            passedVariables,
            accountId,
            helper,
        };
        command.Validators.Add(result =>
        {
            // Tokens, not values: reading the value of an option that failed its own check throws.
            var usesHelper = result.GetResult(source)?.Tokens is [{ Value: "exec" }];
            if (!usesHelper && result.GetResult(helper)?.Tokens.Count > 0)
            {
                result.AddError("Extra arguments are the helper of --source exec. A key is never accepted as an argument.");
            }
        });
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
