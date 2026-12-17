using System.Runtime.InteropServices;

namespace Tdkd.TestSupport;

/// <summary>The <c>dotnet</c> program that belongs to the runtime this test runs on.</summary>
public static class DotnetHost
{
    /// <summary>
    /// Found from the runtime folder, <c>ROOT/shared/Microsoft.NETCore.App/VERSION</c>, because PATH may name another SDK.
    /// </summary>
    public static string FileName { get; } = Path.GetFullPath(Path.Combine(
        RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
}
