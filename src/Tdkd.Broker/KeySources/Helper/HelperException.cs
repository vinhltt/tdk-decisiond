namespace Tdkd.Broker.KeySources.Helper;

/// <summary>
/// A helper program was not started, or it did not deliver a key. The message completes a sentence that starts with "The
/// helper program of NAME", and never holds anything the helper printed.
/// </summary>
internal sealed class HelperException(string message) : Exception(message);
