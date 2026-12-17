namespace Tdkd.Broker.Update;

/// <summary>A downloaded release has a wrong signature, checksum or version. Nothing was replaced.</summary>
internal sealed class ReleaseVerificationException(string message) : Exception(message);
