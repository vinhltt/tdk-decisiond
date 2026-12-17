namespace Tdkd.Contracts.Upstream;

/// <summary>The header that carries the key. With a scheme, the value is "scheme key"; without one it is the bare key.</summary>
public sealed record AuthHeader(string Name, string? Scheme)
{
    public static AuthHeader Bearer { get; } = new("Authorization", "Bearer");

    /// <summary>The standard header gets the Bearer scheme; any other header, such as x-api-key, carries the bare key.</summary>
    public static AuthHeader FromName(string name) =>
        name.Equals(Bearer.Name, StringComparison.OrdinalIgnoreCase) ? Bearer : new(name, null);
}
