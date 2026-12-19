using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>What the tests of this folder need on top of <see cref="Requirements"/>.</summary>
internal static class MacRequirements
{
    public static void System() => Assert.SkipUnless(OperatingSystem.IsMacOS(), "macOS only");

    /// <summary>
    /// Where the system asks before a program may debug another one, a probe waits for an answer and shows nothing about the
    /// broker. The script for the security tests makes the system allow it.
    /// </summary>
    public static async Task DebuggingAsync()
    {
        Requirements.Need(!Environment.IsPrivilegedProcess, "Root reads every process, which shows nothing about the broker");
        var rule = await ProcessRunner.RunAsync("/usr/bin/security", ["authorizationdb", "read", "system.privilege.taskport"]);
        Requirements.Need(
            rule.StandardOutput.Contains("<string>allow</string>", StringComparison.Ordinal),
            "Needs a machine where every program may debug others without asking");
    }
}
