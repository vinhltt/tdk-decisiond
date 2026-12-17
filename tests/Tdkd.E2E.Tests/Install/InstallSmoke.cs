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

    private static void Require(string variable) =>
        Assert.SkipUnless(Environment.GetEnvironmentVariable(variable) == "1", $"Runs only with {variable}=1");
}
