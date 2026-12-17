using System.Net.Sockets;

namespace MacSpike;

/// <summary>Shows which variables the runtime saw and whether two of its own settings took effect.</summary>
internal static class EnvironmentReport
{
    public static int Run(IReadOnlyDictionary<string, string> options)
    {
        var names = Environment.GetEnvironmentVariables().Keys.Cast<string>().Order(StringComparer.Ordinal).ToList();
        Console.WriteLine(
            $"key={(Early.Key() is null ? "absent" : "present")} ipv6={Socket.OSSupportsIPv6} "
            + $"gc_limit={GC.GetGCMemoryInfo().TotalAvailableMemoryBytes} {Early.Describe()} variables={string.Join(',', names)}");
        Early.Ready();
        return 0;
    }
}
