using System.Globalization;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Profiles;

/// <param name="Level">Where the number was set: <c>root</c>, <c>provider</c> or <c>profile</c>, or <c>default</c>.</param>
internal readonly record struct BatchLimit(int Value, string Level);

/// <summary>How fast a batch may ask one provider or endpoint.</summary>
/// <param name="MaxParallel">Requests that run at the same time.</param>
/// <param name="RequestsPerMinute">Requests that start in any 60 seconds; zero stands for no limit.</param>
internal sealed record BatchLimits(BatchLimit MaxParallel, BatchLimit RequestsPerMinute)
{
    /// <summary>Each number comes from the most exact level that has it, whatever the level says about the other one.</summary>
    /// <param name="provider">Name of a provider, a declared endpoint or a local one.</param>
    /// <param name="profile">Null when none is selected, which only a local endpoint allows.</param>
    public static BatchLimits In(UserConfig config, string provider, string? profile)
    {
        (string Level, RateLimits? Limits)[] levels =
        [
            ("profile", profile is null ? null : config.Profiles.GetValueOrDefault(profile)?.Providers.GetValueOrDefault(provider)?.RateLimits),
            ("provider", config.Providers.GetValueOrDefault(provider)?.RateLimits),
            ("root", config.RateLimits),
        ];
        return new BatchLimits(
            Find(limits => limits.MaxParallel, RateLimits.DefaultMaxParallel),
            Find(limits => limits.RequestsPerMinute, RateLimits.DefaultRequestsPerMinute));

        BatchLimit Find(Func<RateLimits, int?> field, int otherwise)
        {
            foreach (var (level, limits) in levels)
            {
                if (limits is not null && field(limits) is { } value)
                {
                    return new BatchLimit(value, level);
                }
            }

            return new BatchLimit(otherwise, "default");
        }
    }

    public override string ToString() => string.Create(
        CultureInfo.InvariantCulture,
        $"{MaxParallel.Value} at a time ({MaxParallel.Level}), "
        + $"{(RequestsPerMinute.Value == 0 ? "no limit" : $"{RequestsPerMinute.Value} requests")} per minute ({RequestsPerMinute.Level})");
}
