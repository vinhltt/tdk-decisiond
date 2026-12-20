using System.Globalization;
using System.Runtime.Versioning;
using Tdkd.Broker.Update;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Update;

[UnsupportedOSPlatform("windows")]
public sealed class UnixFileTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public UnixFileTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix files only");

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task The_identity_of_a_file_is_the_one_the_system_tool_reports()
    {
        var file = _directory.PathOf("sample");
        File.WriteAllText(file, "sample");

        // The second one is on another file system.
        foreach (var path in new[] { file, "/dev/null" })
        {
            Assert.Equal(await AskSystemAsync(path), UnixFile.IdentityOf(path));
        }
    }

    [Fact]
    public void Two_files_differ_and_a_link_leads_to_the_same_file()
    {
        var (file, other, link) = (_directory.PathOf("sample"), _directory.PathOf("other"), _directory.PathOf("link"));
        File.WriteAllText(file, "sample");
        File.WriteAllText(other, "sample");
        File.CreateSymbolicLink(link, file);

        Assert.NotNull(UnixFile.IdentityOf(file));
        Assert.NotEqual(UnixFile.IdentityOf(file), UnixFile.IdentityOf(other));
        Assert.Equal(UnixFile.IdentityOf(file), UnixFile.IdentityOf(link));
    }

    [Fact]
    public void A_path_that_leads_nowhere_has_no_identity()
    {
        var file = _directory.PathOf("sample");
        File.WriteAllText(file, "sample");

        Assert.Null(UnixFile.IdentityOf(_directory.PathOf("missing")));
        Assert.Null(UnixFile.IdentityOf(_directory.PathOf("missing", "sample")));
        Assert.Null(UnixFile.IdentityOf(Path.Combine(file, "sample")));
    }

    private static async Task<(ulong Device, ulong Inode)> AskSystemAsync(string path)
    {
        string[] question = OperatingSystem.IsMacOS() ? ["-f", "0 %d %i", path] : ["-c", "%Hd %Ld %i", path];
        var answer = await ProcessRunner.RunAsync("stat", question);
        var numbers = answer.StandardOutput.Trim().Split(' ').Select(text => ulong.Parse(text, CultureInfo.InvariantCulture)).ToArray();
        return ((numbers[0] << 32) | numbers[1], numbers[2]);
    }
}
