using System.Text.RegularExpressions;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Update;

public partial class InstallScriptKeyTests
{
    [Theory]
    [InlineData("install.sh")]
    [InlineData("install.ps1")]
    public void An_install_script_holds_the_committed_release_key_and_no_other(string script)
    {
        var committed = Normalize(File.ReadAllText(RepositoryRoot.PathOf("eng", "release-signing-key.pub.pem")));
        var text = Normalize(File.ReadAllText(RepositoryRoot.PathOf("install", script)));

        Assert.Equal(committed, Assert.Single(KeyBlocks().Matches(text)).Value);
        Assert.Single(KeyStarts().Matches(text));
    }

    private static string Normalize(string text) => text.ReplaceLineEndings("\n").Trim();

    [GeneratedRegex("-----BEGIN PUBLIC KEY-----.*?-----END PUBLIC KEY-----", RegexOptions.Singleline)]
    private static partial Regex KeyBlocks();

    /// <summary>How every P-256 key starts in Base64, with or without the lines around it.</summary>
    [GeneratedRegex("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE")]
    private static partial Regex KeyStarts();
}
