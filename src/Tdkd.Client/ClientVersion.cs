using System.Reflection;

namespace Tdkd.Client;

internal static class ClientVersion
{
    /// <summary>The version that <c>--version</c> prints.</summary>
    public static string Current { get; } =
        typeof(ClientVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The build did not set a version");
}
