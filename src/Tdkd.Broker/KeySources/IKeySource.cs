using Tdkd.Contracts.Protocol;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.KeySources;

/// <summary>Fetches the key of one binding at unlock.</summary>
internal interface IKeySource
{
    KeySourceKind Kind { get; }

    /// <summary>
    /// Returns the key bytes in a new buffer. The caller owns it and zeroes it with
    /// <see cref="System.Security.Cryptography.CryptographicOperations.ZeroMemory"/>. A key never becomes a text object.
    /// </summary>
    /// <param name="binding">A binding whose <see cref="VaultBinding.Key"/> has this source's kind.</param>
    /// <exception cref="KeySourceException">The key cannot be fetched, or the source failed a check.</exception>
    byte[] Resolve(VaultBinding binding);
}

/// <summary>A key source was refused. The message names the binding and the reason, never output of a helper.</summary>
internal sealed class KeySourceException(string message, Exception? innerException = null)
    : Exception(message, innerException);
