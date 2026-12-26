using Tdkd.Client.Commands;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Fallback;

/// <summary>One entry of a list of models, compared with what the broker offers.</summary>
/// <param name="Model">The model to ask for; null when the entry names none and its provider is not available.</param>
/// <param name="FullModelId">
/// The same for two names of one model. Null when <paramref name="Model"/> is null or this version cannot use it.
/// </param>
/// <param name="Problem">Why the entry cannot be asked; null when it can.</param>
internal sealed record ModelOrderEntry(
    string Provider, string? Model, string? FullModelId, BindingStatus? Binding, ClientException? Problem)
{
    /// <summary>The entry as it is written on a command line.</summary>
    public string Name => NameOf(Provider, Model);

    /// <summary>One of <see cref="FallbackReason"/>; null when the entry can be asked.</summary>
    public string? ProblemReason => Problem is null ? null : FallbackRule.Decide(Problem).Reason;

    public static string NameOf(string provider, string? model) => model is null ? provider : $"{provider}/{model}";

    /// <summary>
    /// The whole list, in its order. Two entries can turn out to be one model only here, for example when one of them names the
    /// default of its provider and the other names no model.
    /// </summary>
    public static IReadOnlyList<ModelOrderEntry> ResolveAll(
        IReadOnlyList<ModelChoice> order, UnlockedProfile profile, BrokerGuidance guidance)
    {
        var seen = new HashSet<(string Provider, string Model)>();
        return
        [
            .. order.Select(choice => Resolve(choice, profile, guidance))
                .Select(entry => entry.FullModelId is not { } id || seen.Add((entry.Provider, id))
                    ? entry
                    : entry with { Problem = Known(FailureKind.Duplicate, "the list has the same provider and model before") }),
        ];
    }

    /// <summary>An entry names only what the broker offers. An endpoint in <c>config.json</c> without a key is never used.</summary>
    private static ModelOrderEntry Resolve(ModelChoice choice, UnlockedProfile profile, BrokerGuidance guidance)
    {
        try
        {
            var binding = BindingChoice.Find(profile, choice.Provider, guidance);
            var adapter = BindingChoice.AdapterFor(binding).Adapter;
            var model = choice.Model ?? BindingChoice.DefaultModel(binding);
            var id = adapter.FullIdOf(model);
            var problem = id is null
                ? NotAllowed($"this version of tdkd cannot use the model {model} with {binding.Name}")
                : binding.AllowedModels?.Contains(id, StringComparer.Ordinal) == false
                ? NotAllowed($"the user did not allow the model {id} for {binding.Name}")
                : null;
            return new ModelOrderEntry(choice.Provider, model, id, binding, problem);
        }
        catch (ClientException exception) when (exception.Kind == FailureKind.ProviderNotAvailable)
        {
            return new ModelOrderEntry(choice.Provider, choice.Model, null, null, exception);
        }
    }

    private static ClientException NotAllowed(string problem) => Known(FailureKind.ModelNotAllowed, SafeText.OneLine(problem));

    private static ClientException Known(FailureKind kind, string problem) => new(ExitCodes.NotAllowed, problem) { Kind = kind };
}
