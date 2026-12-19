using System.Text;
using Tdkd.Contracts.Upstream;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;

namespace Tdkd.E2E.Tests.Live;

/// <summary>
/// The real key of one provider. Whoever starts the tests puts it into the folder that TDKD_LIVE_KEYS names, as
/// <c>openrouter.key</c> for example. Cloudflare needs <c>cloudflare.account-id</c> as well. Each file holds one line.
/// </summary>
internal sealed class LiveKey
{
    private const string FolderVariable = "TDKD_LIVE_KEYS";

    private readonly string _keyFile;
    private readonly string? _accountIdFile;

    private LiveKey(string keyFile, string? accountIdFile)
    {
        _keyFile = keyFile;
        _accountIdFile = accountIdFile;
    }

    /// <summary>What <c>key add</c> asks for after the passphrase. The key goes from its file straight to the prompt.</summary>
    public PtyStep[] Steps =>
    [
        .. _accountIdFile is null
            ? Array.Empty<PtyStep>()
            : [PtyStep.TypeText("(not a secret; its dashboard shows it): ", File.ReadAllText(_accountIdFile).Trim() + "\n")],
        PtyStep.TypeFile("(not shown while you type): ", _keyFile),
    ];

    /// <summary>Skips the current test while the key of the provider is missing.</summary>
    public static LiveKey Require(string provider)
    {
        var setting = Environment.GetEnvironmentVariable(FolderVariable);
        Assert.SkipWhen(string.IsNullOrEmpty(setting), $"Waiting for a key: {FolderVariable} names no folder");
        var folder = Path.GetFullPath(setting!, RepositoryRoot.PathOf());
        Assert.True(Directory.Exists(folder), $"The folder in {FolderVariable} does not exist");

        var keyFile = Path.Combine(folder, $"{provider}.key");
        var accountIdFile = provider == ProviderNames.Cloudflare ? Path.Combine(folder, $"{provider}.account-id") : null;
        foreach (var file in new[] { keyFile, accountIdFile }.OfType<string>())
        {
            Assert.SkipUnless(File.Exists(file), $"Waiting for a key: {Path.GetFileName(file)} is missing");
        }

        return new LiveKey(keyFile, accountIdFile);
    }

    /// <summary>Neither the files of the user nor anything that was printed holds the key. A failure names only the place.</summary>
    public void AssertNotLeakedBy(BrokerSandbox user)
    {
        var key = File.ReadAllBytes(_keyFile).AsSpan().Trim("\r\n"u8).ToArray();
        Assert.True(key.Length > 0, $"{Path.GetFileName(_keyFile)} is empty");
        Assert.DoesNotContain(LeakScan.FilesBelow(user.UserDirectory), file => IsIn(SharedFile.ReadAllBytes(file)));
        Assert.False(IsIn(Encoding.UTF8.GetBytes(user.Printed)), "A program printed the key");

        bool IsIn(ReadOnlySpan<byte> content) => content.IndexOf(key) >= 0;
    }
}
