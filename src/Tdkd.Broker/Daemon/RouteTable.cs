using System.Collections.Frozen;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Daemon;

/// <summary>One call a binding may make: the method and path the client names, and the fixed address it stands for.</summary>
/// <param name="TemplatePath">Path as the client sends it, with the account placeholder still in it.</param>
/// <param name="Target">Complete upstream address, with the account id filled in.</param>
internal sealed record UpstreamRoute(string Method, string TemplatePath, Uri Target, string? FixedModel);

/// <summary>Everything the daemon knows about one unlocked binding, except its key.</summary>
internal sealed class UnlockedBinding
{
    private readonly FrozenDictionary<(string Method, string Path), UpstreamRoute> _routes;

    public UnlockedBinding(
        BudgetKey id,
        BindingKind kind,
        UpstreamOrigin origin,
        WireFormat format,
        AuthHeader auth,
        KeySourceKind? keySource,
        IReadOnlyList<string>? allowedModels,
        BudgetLimit budget,
        string? caCertificatePem,
        IEnumerable<UpstreamRoute> routes)
    {
        Id = id;
        Kind = kind;
        Origin = origin;
        Format = format;
        Auth = auth;
        KeySource = keySource;
        AllowedModels = allowedModels;
        Budget = budget;
        CaCertificatePem = caCertificatePem;
        _routes = routes.ToFrozenDictionary(route => (route.Method, route.TemplatePath));
    }

    public BudgetKey Id { get; }

    public string Name => Id.Binding;

    public BindingKind Kind { get; }

    public UpstreamOrigin Origin { get; }

    public WireFormat Format { get; }

    public AuthHeader Auth { get; }

    /// <summary>Null for an endpoint that needs no key.</summary>
    public KeySourceKind? KeySource { get; }

    /// <summary>Null allows any model; an empty list allows none.</summary>
    public IReadOnlyList<string>? AllowedModels { get; }

    public BudgetLimit Budget { get; }

    /// <summary>The only authority trusted for this origin, or null for the system's authorities.</summary>
    public string? CaCertificatePem { get; }

    public IEnumerable<UpstreamRoute> Routes => _routes.Values;

    /// <summary>
    /// Compares method and path as exact strings. A path with a dot segment, an escape, another case, an extra slash or a
    /// query is simply a different string, so it matches nothing.
    /// </summary>
    public UpstreamRoute? FindRoute(string method, string path) => _routes.GetValueOrDefault((method, path));

    public bool AllowsModel(string model) => AllowedModels is null || AllowedModels.Contains(model, StringComparer.Ordinal);
}

internal sealed record UnlockedRoutes(string Name, string? DefaultBinding, IReadOnlyList<UnlockedBinding> Bindings);

/// <summary>Outcome of looking up a forward request.</summary>
/// <param name="Error">A broker error code, or null on a match.</param>
/// <param name="Profile">The profile's name when the vault has such a profile, whether it is unlocked or not.</param>
internal readonly record struct RouteMatch(string? Error, string? Profile, UnlockedBinding? Binding, UpstreamRoute? Route);

/// <summary>
/// Where each unlocked binding may send requests. It is built once, from the open vault, and never changes afterwards:
/// editing a file or the vault while the broker holds keys cannot point a key at another address.
/// </summary>
internal sealed class RouteTable
{
    // A declared endpoint chooses its own header name, but not one that would change how the request itself is framed.
    private static readonly string[] ReservedHeaders =
        ["Host", "Content-Length", "Content-Type", "Transfer-Encoding", "Connection", "Upgrade", "TE", "Expect", "User-Agent"];

    private readonly FrozenDictionary<string, UnlockedRoutes> _profiles;
    private readonly FrozenSet<string> _lockedProfiles;

    private RouteTable(IEnumerable<UnlockedRoutes> profiles, IEnumerable<string> lockedProfiles)
    {
        Profiles = [.. profiles];
        _profiles = Profiles.ToFrozenDictionary(profile => profile.Name, StringComparer.Ordinal);
        _lockedProfiles = lockedProfiles.ToFrozenSet(StringComparer.Ordinal);
    }

    public IReadOnlyList<UnlockedRoutes> Profiles { get; }

    public IEnumerable<UnlockedBinding> Bindings => Profiles.SelectMany(profile => profile.Bindings);

    /// <summary>Copies what the daemon needs out of the vault. The payload may be disposed afterwards.</summary>
    /// <param name="profiles">Names of the profiles to unlock; each must exist.</param>
    /// <exception cref="VaultException">A profile is missing, or a binding cannot be turned into fixed routes.</exception>
    public static RouteTable Freeze(VaultPayload payload, IReadOnlyCollection<string> profiles)
    {
        var unlocked = new List<UnlockedRoutes>();
        foreach (var name in profiles.Distinct(StringComparer.Ordinal))
        {
            var profile = payload.FindProfile(name)
                ?? throw new VaultException(VaultError.NotFound, "The vault has no profile of that name");
            unlocked.Add(new UnlockedRoutes(
                profile.Name,
                profile.DefaultBinding,
                [.. profile.Bindings.Select(binding => FreezeBinding(profile.Name, binding))]));
        }

        var locked = payload.Profiles.Select(profile => profile.Name).Except(profiles, StringComparer.Ordinal);
        return new RouteTable(unlocked, locked);
    }

    /// <summary>Finds the fixed upstream address for what a client asked, or says why there is none.</summary>
    public RouteMatch Find(string profile, string binding, string method, string path)
    {
        if (!_profiles.TryGetValue(profile, out var routes))
        {
            return _lockedProfiles.TryGetValue(profile, out var locked)
                ? new RouteMatch(BrokerErrorCodes.ProfileNotUnlocked, locked, null, null)
                : new RouteMatch(BrokerErrorCodes.ProfileNotFound, null, null, null);
        }

        var found = routes.Bindings.FirstOrDefault(candidate => candidate.Name == binding);
        if (found is null)
        {
            return new RouteMatch(BrokerErrorCodes.BindingNotFound, routes.Name, null, null);
        }

        var route = found.FindRoute(method, path);
        return route is null
            ? new RouteMatch(BrokerErrorCodes.RouteNotAllowed, routes.Name, found, null)
            : new RouteMatch(null, routes.Name, found, route);
    }

    private static UnlockedBinding FreezeBinding(string profile, VaultBinding binding)
    {
        var id = new BudgetKey(profile, binding.Name);
        var builtIn = BuiltInRoutes.Find(binding.Name);
        if (builtIn is not null)
        {
            if (binding.Endpoint is not null || binding.Key is null)
            {
                throw Invalid(id, "is a built-in provider and needs a key and no address of its own");
            }

            return new UnlockedBinding(
                id, BindingKind.Provider, builtIn.Origin, builtIn.Format, builtIn.Auth, binding.Key.Source,
                Copy(binding.AllowedModels), binding.Budget, null,
                builtIn.Routes.Select(route => Resolve(id, builtIn.Origin, route, binding.AccountId)));
        }

        var endpoint = binding.Endpoint ?? throw Invalid(id, "is neither a built-in provider nor a declared endpoint");
        if (ProviderNames.IsBuiltIn(binding.Name))
        {
            throw Invalid(id, "uses the name of a built-in provider for another address");
        }

        if (!IsUsableHeaderName(endpoint.Auth.Name))
        {
            throw Invalid(id, "names an authentication header that cannot be sent");
        }

        if (binding.Key is not null && endpoint.Origin.KeyProblem is { } problem)
        {
            throw Invalid(id, $"cannot use its key. {problem}. Remove the endpoint and add it again to change its address");
        }

        return new UnlockedBinding(
            id, BindingKind.Endpoint, endpoint.Origin, endpoint.Format, endpoint.Auth, binding.Key?.Source,
            Copy(binding.AllowedModels), binding.Budget, endpoint.CaCertificatePem,
            WireFormats.EndpointRoutes(endpoint.Format).Select(route => Resolve(id, endpoint.Origin, route, null)));
    }

    private static UpstreamRoute Resolve(BudgetKey id, UpstreamOrigin origin, RouteTemplate template, string? accountId)
    {
        string path;
        try
        {
            path = template.ResolvePath(accountId);
        }
        catch (ArgumentException)
        {
            throw Invalid(id, "needs a valid account id");
        }

        // The address is built once, here. If the path did not survive unchanged, something in it would be read as an
        // escape, a dot segment or a query, and the request would not go where the table says.
        var target = new Uri(origin.Uri, path);
        if (target.AbsolutePath != path || target.Query.Length > 0 || target.Fragment.Length > 0
            || target.GetLeftPart(UriPartial.Authority) != origin.ToString())
        {
            throw Invalid(id, "has a route that does not stay inside its origin");
        }

        return new UpstreamRoute(template.Method, template.Path, target, template.FixedModel);
    }

    private static bool IsUsableHeaderName(string name) =>
        name.Length is > 0 and <= 64
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && !ReservedHeaders.Contains(name, StringComparer.OrdinalIgnoreCase)
        && !name.StartsWith("X-Tdkd-", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string>? Copy(List<string>? models) => models is null ? null : [.. models];

    private static VaultException Invalid(BudgetKey id, string problem) =>
        new(VaultError.Corrupted, $"Binding {id.Binding} of profile {id.Profile} {problem}");
}
