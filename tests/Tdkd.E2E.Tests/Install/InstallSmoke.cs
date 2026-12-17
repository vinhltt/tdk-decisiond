namespace Tdkd.E2E.Tests.Install;

/// <summary>
/// Tests that need more than this machine run only when the smoke script asks for them by setting a variable.
/// </summary>
internal static class InstallSmoke
{
    /// <summary>Set by <c>eng/ci/install-smoke.sh</c>: the test talks to GitHub.</summary>
    public static void RequireNetwork() => Require("TDKD_TEST_NETWORK");

    /// <summary>Set by <c>eng/ci/install-smoke.sh</c>: the test starts containers with podman and installs packages in them.</summary>
    public static void RequireContainers() => Require("TDKD_TEST_CONTAINERS");

    /// <summary>Set by <c>eng/ci/post-release-smoke.sh</c>: the test installs the newest real release.</summary>
    public static void RequirePublishedRelease() => Require("TDKD_TEST_PUBLISHED_RELEASE");

    /// <summary>
    /// Set by <c>eng/ci/install-smoke.ps1</c> on a CI runner: the test installs into Program Files and changes the PATH of the
    /// computer, and puts both back.
    /// </summary>
    public static void RequireSystemInstall() => Require("TDKD_TEST_SYSTEM_INSTALL");

    private static void Require(string variable) =>
        Assert.SkipUnless(Environment.GetEnvironmentVariable(variable) == "1", $"Runs only with {variable}=1");
}
