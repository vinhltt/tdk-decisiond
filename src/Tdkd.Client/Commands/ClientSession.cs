using Tdkd.Client.Profiles;
using Tdkd.Client.Transport;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Client.Commands;

/// <summary>The settings, the selected profile and the broker connection of one command.</summary>
internal sealed class ClientSession : IDisposable
{
    private readonly UserConfig _config;

    /// <exception cref="ClientException">The settings or the selected profile are invalid.</exception>
    public ClientSession(ClientContext context, string? profileOption)
    {
        _config = UserConfigFile.Load(TdkdPaths.For(context.User).ConfigFile);
        Selected = new ProfileSelector(context.User, _config).Select(profileOption, context.CurrentDirectory());
        Broker = new BrokerClient(context);
    }

    /// <summary>Null when no source names a profile.</summary>
    public SelectedProfile? Selected { get; }

    public BrokerClient Broker { get; }

    public IReadOnlyList<LocalEndpoint> LocalEndpoints => _config.LocalEndpoints;

    /// <summary>The list of models of the selected profile; null when it has none.</summary>
    public IReadOnlyList<ModelChoice>? ModelOrder =>
        _config.ModelOrder.FirstOrDefault(order => order.Profile == Selected?.Name)?.Models;

    /// <summary>How fast a batch may ask a provider or an endpoint.</summary>
    /// <param name="profile">Null when none is selected.</param>
    public BatchLimits LimitsFor(string provider, string? profile) => BatchLimits.In(_config, provider, profile);

    public void Dispose() => Broker.Dispose();

    /// <summary>Returns the selected profile as the broker reports it.</summary>
    /// <exception cref="ClientException">No broker runs, no profile is selected, or it is not unlocked.</exception>
    public async Task<UnlockedProfile> RequireProfileAsync(CancellationToken cancellationToken)
    {
        // The broker comes first: while it is locked, the user has to act whatever the profile is.
        var broker = await Broker.GetStatusAsync(cancellationToken);
        if (Selected is null)
        {
            throw new ClientException(
                ExitCodes.ProfileInvalid,
                $"no profile is selected for this directory. {UnlockedNames(broker.Status)}. Pass --profile, or ask the user "
                + "to run 'tdkd-broker profile bind' for this directory");
        }

        // A profile that is not unlocked never falls back to another one, because the other one has other keys and budgets.
        return broker.Status.Profiles.FirstOrDefault(profile => profile.Name == Selected.Name)
            ?? throw new ClientException(
                ExitCodes.ProfileNotUnlocked,
                $"the profile {Selected.Name} (from {Selected.Source}) is {Broker.Guidance.MissingProfile(Selected.Name)}");
    }

    /// <summary>Returns the keyless endpoint with this name from <c>config.json</c>, or null.</summary>
    /// <exception cref="ClientException">The endpoint is not on this machine.</exception>
    public (LocalEndpoint Endpoint, UpstreamOrigin Origin)? FindLocalEndpoint(string name)
    {
        // An entry cannot take over the name of a provider and so redirect its requests.
        if (ProviderNames.IsBuiltIn(name) || LocalEndpoints.FirstOrDefault(item => item.Name == name) is not { } endpoint)
        {
            return null;
        }

        return UpstreamOrigin.TryParse(endpoint.Origin, out var origin, out _) && origin.IsLoopback
            ? (endpoint, origin)
            : throw new ClientException(
                ExitCodes.NotAllowed,
                $"the endpoint {SafeText.OneLine(name)} in config.json is not a loopback address. An endpoint on another "
                + "machine needs the broker; the user can add it with 'tdkd-broker endpoint add'");
    }

    private static string UnlockedNames(BrokerStatus status) => status.Profiles.Count == 0
        ? "The broker has no unlocked profile"
        : $"Unlocked profiles: {SafeText.OneLine(string.Join(", ", status.Profiles.Select(profile => profile.Name)))}";
}
