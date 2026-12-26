using Tdkd.Client.Decisions;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Fallback;

/// <summary>
/// Asks the models of a profile in order until one gives a judgment. Every model that gave none is reported, because the
/// probabilities of different models cannot be compared.
/// </summary>
/// <param name="order">At least one entry. A single one fails like a request without a list.</param>
/// <param name="window">When it ends, the models that are left are not asked.</param>
/// <param name="error">Gets one line for each model that gave no answer.</param>
internal sealed class ModelOrderWalk(
    UnlockedProfile profile, IReadOnlyList<ModelChoice> order, BrokerGuidance guidance, SendWindow window, TextWriter error)
{
    private readonly List<SkippedModel> _skipped = [];
    private readonly HashSet<(string Provider, string Model)> _seen = [];
    private readonly HashSet<string> _failedProviders = new(StringComparer.Ordinal);

    /// <param name="askAsync">Asks one model of one provider or endpoint of the profile.</param>
    /// <exception cref="ClientException">
    /// Either the failure that stopped the list, or one with the exit code of the first entry when no model gave an answer.
    /// </exception>
    public async Task<DecisionAnswer> RunAsync(
        Func<BindingStatus, string, CancellationToken, Task<DecisionAnswer>> askAsync, CancellationToken cancellationToken)
    {
        (string Name, ClientException Failure)? first = null;
        for (var index = 0; index < order.Count; index++)
        {
            var entry = ModelOrderEntry.Resolve(order[index], profile, guidance);
            try
            {
                RequireWorthAsking(entry);
                var answer = await askAsync(entry.Binding!, entry.Model!, cancellationToken);
                return _skipped.Count == 0 ? answer : answer with { FallbackFrom = _skipped };
            }
            catch (ClientException failure) when (order.Count > 1 && FallbackRule.Decide(failure).Step != NextStep.Stop)
            {
                first ??= (entry.Name, failure);
                var isLast = index == order.Count - 1;
                var isLate = !window.IsOpen;
                Report(entry, failure, isLast ? "It was the last model of the list"
                    : isLate ? "There is no time left to ask the next model"
                    : "Asking the next model");
                if (isLate && !isLast)
                {
                    throw NoAnswer(first.Value, NotAskedAfter(index));
                }
            }
        }

        throw NoAnswer(first!.Value, "");
    }

    /// <exception cref="ClientException">It is known without a request that the entry gives no answer.</exception>
    private void RequireWorthAsking(ModelOrderEntry entry)
    {
        if (entry.FullModelId is { } id && !_seen.Add((entry.Provider, id)))
        {
            throw Known(FailureKind.Duplicate, "the list has the same provider and model before");
        }

        if (_failedProviders.Contains(entry.Provider))
        {
            throw Known(FailureKind.ProviderFailedBefore, "the failure before was one of the whole account at this provider");
        }

        if (entry.Problem is { } problem)
        {
            throw problem;
        }
    }

    private void Report(ModelOrderEntry entry, ClientException failure, string next)
    {
        var (step, reason) = FallbackRule.Decide(failure);
        if (step == NextStep.AskNextProvider)
        {
            _failedProviders.Add(entry.Provider);
        }

        _skipped.Add(new SkippedModel
        {
            Provider = entry.Provider,
            Model = entry.Model,
            Reason = reason!,
            Status = failure.Status,
            ProviderCode = failure.ProviderCode,
        });

        // Without the advice, which is for somebody whose question got no answer at all.
        var what = step == NextStep.Skip ? "is skipped" : "gave no answer";
        error.WriteLine($"tdkd: {entry.Name} {what}: {failure.Problem}. {next}");
    }

    private string NotAskedAfter(int index)
    {
        var names = order.Skip(index + 1).Select(choice => ModelOrderEntry.NameOf(choice.Provider, choice.Model));
        return $" No request is sent later than {SendWindow.Length.TotalSeconds} seconds after the start, so these were not "
            + $"asked: {string.Join(", ", names)}.";
    }

    private ClientException NoAnswer((string Name, ClientException Failure) first, string notAsked)
    {
        var advice = first.Failure.Advice is { } known ? $" About {first.Name}: {known}" : "";
        return new ClientException(
            first.Failure.ExitCode,
            $"no model in the list of the profile {profile.Name} gave an answer; the lines above say why.{notAsked}{advice}");
    }

    // The exit code is never used, because the first entry has none before it.
    private static ClientException Known(FailureKind kind, string problem) =>
        new(ExitCodes.NotAllowed, problem) { Kind = kind };
}
