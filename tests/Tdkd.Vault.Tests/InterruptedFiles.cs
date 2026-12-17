using Tdkd.Vault.Storage;

namespace Tdkd.Vault.Tests;

internal sealed class PowerLossException : Exception;

/// <summary>Loses power in the middle of the given write, counted from one.</summary>
internal sealed class InterruptedFiles(string dataDirectory, string stateDirectory, int interruptedWrite)
    : VaultFiles(dataDirectory, stateDirectory)
{
    private int _writes;

    public override void Replace(string path, ReadOnlySpan<byte> content)
    {
        if (++_writes == interruptedWrite)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path + ".tmp", content[..(content.Length / 2)]);
            throw new PowerLossException();
        }

        base.Replace(path, content);
    }
}
