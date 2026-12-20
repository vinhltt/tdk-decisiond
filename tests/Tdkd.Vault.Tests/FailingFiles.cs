using System.ComponentModel;
using Tdkd.Vault.Storage;

namespace Tdkd.Vault.Tests;

/// <summary>
/// The disk refuses the given write, counted from one: either before the file is replaced, or after that, when only the
/// confirmation is missing. All other writes work.
/// </summary>
internal sealed class FailingFiles(string dataDirectory, string stateDirectory, int failingWrite, bool isReplaced)
    : VaultFiles(dataDirectory, stateDirectory)
{
    public const string Reason = "Input/output error";

    private int _writes;

    public override void Replace(string path, ReadOnlySpan<byte> content)
    {
        var isFailing = ++_writes == failingWrite;
        if (isFailing && !isReplaced)
        {
            throw new IOException(Reason);
        }

        base.Replace(path, content);
        if (isFailing)
        {
            throw new UnconfirmedWriteException(Reason, new Win32Exception(5));
        }
    }
}
