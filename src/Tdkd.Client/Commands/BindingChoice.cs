using Tdkd.Client.Providers;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Commands;

/// <summary>Picks the provider or endpoint of a profile, its adapter and its default model.</summary>
internal static class BindingChoice
{
    /// <param name="provider">Value of <c>--provider</c>; null selects the profile's default.</param>
    /// <exception cref="ClientException">The profile has no such binding, or no default.</exception>
    public static BindingStatus Find(UnlockedProfile profile, string? provider, BrokerGuidance guidance)
    {
        // With a single binding there is nothing to choose, even when the profile names no default.
        var name = provider ?? profile.DefaultBinding ?? (profile.Bindings.Count == 1 ? profile.Bindings[0].Name : null);
        if (profile.Bindings.FirstOrDefault(binding => binding.Name == name) is { } found)
        {
            return found;
        }

        var problem = name is null
            ? $"the profile {profile.Name} has no default provider"
            : $"the profile {profile.Name} has no provider or endpoint named {SafeText.OneLine(name)}";
        var known = profile.Bindings.Count == 0
            ? $"It has none yet; {guidance.AddKey(profile.Name)}"
            : $"It has: {SafeText.OneLine(string.Join(", ", profile.Bindings.Select(binding => binding.Name)))}";
        throw new ClientException(ExitCodes.NotAllowed, problem)
        {
            Kind = FailureKind.ProviderNotAvailable,
            Advice = known,
        };
    }

    /// <exception cref="ClientException">The broker knows a provider that this version of the client does not.</exception>
    public static BuiltInAdapter AdapterFor(BindingStatus binding) => binding.Kind == BindingKind.Endpoint
        ? ProviderCatalog.ForEndpoint(binding.Format)
        : ProviderCatalog.FindBuiltIn(binding.Name) ?? throw new ClientException(
            ExitCodes.NotAllowed, $"this version of tdkd does not support the provider {SafeText.OneLine(binding.Name)}")
        {
            Kind = FailureKind.ProviderNotAvailable,
            Advice = "Ask the user to update it",
        };

    /// <summary>
    /// Model for a request that names none. When the user allowed exactly one, every other model would be refused, so that one
    /// is used; otherwise it is the pinned default of the provider.
    /// </summary>
    public static string DefaultModel(BindingStatus binding) =>
        binding.AllowedModels is [var only] ? only : AdapterFor(binding).DefaultModel;
}
