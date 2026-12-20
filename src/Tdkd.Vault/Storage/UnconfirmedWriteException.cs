namespace Tdkd.Vault.Storage;

/// <summary>
/// A file has its new content, but the system did not confirm that this will survive a power loss. Everything that reads the
/// file from now on sees the new content.
/// </summary>
public sealed class UnconfirmedWriteException(string message, Exception? innerException) : IOException(message, innerException);
