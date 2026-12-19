namespace Tdkd.Broker.Daemon;

/// <summary>Who is at the other end of a local connection. The system says so, never the program itself.</summary>
/// <param name="Account">
/// The account the program runs under, as the system writes it: the user id in decimal digits on Linux and macOS, and the
/// security identifier on Windows. Equal text means the same account.
/// </param>
/// <param name="WorkingDirectory">
/// The directory the program works in, or null when the system does not tell, for example because the program belongs to
/// another user.
/// </param>
internal sealed record BrokerPeer(int ProcessId, string Account, string? WorkingDirectory);
