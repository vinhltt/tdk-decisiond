namespace Tdkd.E2E.Tests.Support;

/// <summary>
/// What a test needs from the machine. A test skips itself where that is missing, and says what it is. The security job
/// sets TDKD_REQUIRE_SECURITY_TOOLS=1, and then a missing part is a failure, because a skipped test proves nothing.
/// </summary>
internal static class Requirements
{
    private static readonly bool IsStrict = Environment.GetEnvironmentVariable("TDKD_REQUIRE_SECURITY_TOOLS") == "1";

    /// <summary>The broker listens only on Linux in this version.</summary>
    public static void Linux() =>
        Assert.SkipUnless(OperatingSystem.IsLinux(), "The broker of this version can be unlocked only on Linux");

    /// <summary>Returns the path of the first program that is installed.</summary>
    public static string Program(params string[] names)
    {
        var found = names
            .SelectMany(name => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(folder => Path.Combine(folder, name)))
            .FirstOrDefault(File.Exists);
        Need(found is not null, $"Needs one of these programs, which is not installed: {string.Join(", ", names)}");
        return found!;
    }

    public static void Need(bool isMet, string requirement)
    {
        Assert.False(IsStrict && !isMet, requirement);
        Assert.SkipUnless(isMet, requirement);
    }
}
