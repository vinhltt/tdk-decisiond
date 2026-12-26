using System.CommandLine;
using System.Text.Json;
using Tdkd.Client.Decisions;
using Tdkd.Client.Fallback;
using Tdkd.Client.Providers;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Commands;

internal static class ModelsCommand
{
    public static Command Create(ClientContext context)
    {
        var provider = ClientOptions.Provider();
        var profile = ClientOptions.Profile();

        var command = new Command("models", "List the models the selected profile may use, as JSON")
        {
            provider,
            profile,
        };
        command.SetAction((parsed, cancellationToken) => RunAsync(
            context, parsed, parsed.GetValue(provider), parsed.GetValue(profile), cancellationToken));
        return command;
    }

    /// <summary>
    /// Prints what the user allowed. It asks no provider for its catalog, because that would cost a request of the budget and
    /// most providers have no such call.
    /// </summary>
    private static async Task<int> RunAsync(
        ClientContext context, ParseResult parsed, string? provider, string? profile, CancellationToken cancellationToken)
    {
        using var session = new ClientSession(context, profile);
        var models = provider is not null && session.FindLocalEndpoint(provider) is var (endpoint, _)
            ? new ModelList { Profile = session.Selected?.Name, Providers = [Describe(endpoint)] }
            : Describe(
                await session.RequireProfileAsync(cancellationToken), provider, session.ModelOrder, session.Broker.Guidance);
        parsed.InvocationConfiguration.Output.WriteLine(
            JsonSerializer.Serialize(models, DecisionJsonContext.Default.ModelList));
        return ExitCodes.Success;
    }

    private static ModelList Describe(
        UnlockedProfile profile, string? provider, IReadOnlyList<ModelChoice>? order, BrokerGuidance guidance) => new()
    {
        Profile = profile.Name,
        Providers =
        [
            .. (provider is null ? profile.Bindings : [BindingChoice.Find(profile, provider, guidance)])
                .Select(binding => new ProviderModels
                {
                    Provider = binding.Name,
                    DefaultModel = binding.AllowedModels is [] ? null : BindingChoice.DefaultModel(binding),
                    AllowedModels = binding.AllowedModels,
                }),
        ],
        ModelOrder = provider is null ? order?.Select(choice => Describe(choice, profile, guidance)).ToList() : null,
    };

    private static ListedModel Describe(ModelChoice choice, UnlockedProfile profile, BrokerGuidance guidance)
    {
        var entry = ModelOrderEntry.Resolve(choice, profile, guidance);
        return new ListedModel { Provider = entry.Provider, Model = entry.Model, Problem = entry.ProblemReason };
    }

    private static ProviderModels Describe(LocalEndpoint endpoint) => new()
    {
        Provider = endpoint.Name,
        DefaultModel = endpoint.Model ?? ProviderCatalog.ForEndpoint(endpoint.Format).DefaultModel,
    };
}
