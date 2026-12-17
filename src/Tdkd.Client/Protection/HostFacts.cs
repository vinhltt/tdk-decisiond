namespace Tdkd.Client.Protection;

/// <summary>What decides how well a broker can keep its keys from a program of the current user.</summary>
internal sealed record HostFacts
{
    public bool IsRoot { get; init; }

    /// <summary>Groups of the user on Linux and macOS.</summary>
    public IReadOnlyList<string> Groups { get; init; } = [];

    /// <summary>True on WSL when Linux programs can start Windows programs.</summary>
    public bool HasWslInterop { get; init; }

    /// <summary>Whether the Windows account is an administrator, elevated or not; null on other systems.</summary>
    public bool? IsWindowsAdministrator { get; init; }
}

internal interface IHostInspector
{
    HostFacts Inspect();
}
