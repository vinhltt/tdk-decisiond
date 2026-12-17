namespace Tdkd.Broker.Hardening;

/// <summary>The broker refuses to run in this environment. The message names the cause, never a variable's value.</summary>
internal sealed class UnsafeEnvironmentException(string message) : Exception(message);
