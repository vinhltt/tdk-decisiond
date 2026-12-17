using System.Globalization;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Providers;

/// <summary>
/// Turns the values of one provider answer into the common types. A value outside its documented range means that the
/// response was misread, so it is refused instead of being passed on as a judgment.
/// </summary>
/// <param name="model">Model id the provider reports, or the requested one when it reports none.</param>
internal sealed class AnswerBuilder(DecisionRequest request, AnswerSource source, string model, TokenUsage? usage)
{
    // Providers round, so a sum or an average may miss the end of its range by a little.
    private const double Tolerance = 1e-3;

    public NoulAnswer Noul(double probability)
    {
        var p = Within(probability, 1, "probability");
        return new NoulAnswer
        {
            Answer = p >= 0.5,
            P = p,
            Model = model,
            Provider = source.Provider,
            Profile = source.Profile,
            Usage = usage,
        };
    }

    /// <param name="reported">Probabilities by option name; empty when the provider reports none.</param>
    public ChoiceAnswer Choice(string chosen, IReadOnlyDictionary<string, double> reported)
    {
        var names = OptionNames();
        if (!names.Contains(chosen, StringComparer.Ordinal))
        {
            throw new UpstreamAnswerException("the answer names an option that was not asked about");
        }

        var probabilities = InOrder(names, reported);
        return new ChoiceAnswer
        {
            Answer = chosen,
            P = probabilities?.TryGetValue(chosen, out var p) == true ? p : null,
            Probabilities = probabilities,
            Model = model,
            Provider = source.Provider,
            Profile = source.Profile,
            Usage = usage,
        };
    }

    /// <param name="reported">Probabilities by level number, counted from 0; empty when the provider reports none.</param>
    public ScoreAnswer Score(double score, IReadOnlyDictionary<string, double> reported)
    {
        var levels = Enumerable.Range(0, OptionNames().Count)
            .Select(level => level.ToString(CultureInfo.InvariantCulture))
            .ToList();
        var probabilities = InOrder(levels, reported);
        return new ScoreAnswer
        {
            Answer = Within(score, levels.Count - 1, "score"),
            P = probabilities?.Values.Max(),
            Probabilities = probabilities,
            Model = model,
            Provider = source.Provider,
            Profile = source.Profile,
            Usage = usage,
        };
    }

    private List<string> OptionNames() => [.. (request.Options ?? []).Select(option => option.Name)];

    private static Dictionary<string, double>? InOrder(List<string> names, IReadOnlyDictionary<string, double> reported)
    {
        var probabilities = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (reported.TryGetValue(name, out var probability))
            {
                probabilities.Add(name, Within(probability, 1, "probability"));
            }
        }

        return probabilities.Count > 0 ? probabilities : null;
    }

    private static double Within(double value, double maximum, string what) =>
        value >= -Tolerance && value <= maximum + Tolerance
            ? Math.Clamp(value, 0, maximum)
            : throw new UpstreamAnswerException($"the answer has a {what} outside 0 to {maximum}");
}
