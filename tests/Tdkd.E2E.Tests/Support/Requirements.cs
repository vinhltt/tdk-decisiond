namespace Tdkd.E2E.Tests.Support;

/// <summary>
/// What a test needs from the machine. A test skips itself where that is missing, and says what it is. The security job
/// sets TDKD_REQUIRE_SECURITY_TOOLS=1, and then a missing part is a failure, because a skipped test proves nothing.
/// </summary>
internal static class Requirements
{
    private static readonly bool IsStrict = Environment.GetEnvironmentVariable("TDKD_REQUIRE_SECURITY_TOOLS") == "1";

    /// <summary>
    /// Goes with the trait OnlyOn=Linux, by which the security tests of macOS leave the test out instead of failing because it
    /// was skipped.
    /// </summary>
    /// <param name="reason">Why the test makes no sense elsewhere, or what checks the same thing there.</param>
    public static void Linux(string reason) => Assert.SkipUnless(OperatingSystem.IsLinux(), reason);

    /// <summary>Returns the path of the first program that is installed.</summary>
    public static string Program(params string[] names)
    {
        var found = names.Select(Find).FirstOrDefault(file => file is not null);
        Need(found is not null, $"Needs one of these programs, which is not installed: {string.Join(", ", names)}");
        return found!;
    }

    /// <summary>The reference program for age files. The job that exchanges files with it sets a variable of its own.</summary>
    public static void Age() =>
        Assert.SkipUnless(
            Find("age") is not null || Environment.GetEnvironmentVariable("TDKD_REQUIRE_AGE") == "1",
            "The age program is not installed");

    /// <summary>
    /// An administrator may open every process, so only a user without those rights can show that the broker refuses.
    /// </summary>
    public static void StandardWindowsUser()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");
        Need(!Environment.IsPrivilegedProcess, "Needs a user without administrator rights");
    }

    public static void Need(bool isMet, string requirement)
    {
        Assert.False(IsStrict && !isMet, requirement);
        Assert.SkipUnless(isMet, requirement);
    }

    private static string? Find(string name) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
        .Select(folder => Path.Combine(folder, OperatingSystem.IsWindows() ? $"{name}.exe" : name))
        .FirstOrDefault(File.Exists);
}
