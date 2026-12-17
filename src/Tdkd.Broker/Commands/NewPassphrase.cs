using System.Security.Cryptography;
using Tdkd.Broker.Terminal;
using Tdkd.Vault.Passphrases;

namespace Tdkd.Broker.Commands;

/// <summary>
/// Agrees with the user on a new passphrase. It ends only when the user has typed the passphrase once more, so the caller
/// never encrypts a vault with one that nobody has.
/// </summary>
internal static class NewPassphrase
{
    /// <returns>The passphrase in a buffer that the caller owns and zeroes.</returns>
    /// <exception cref="OperationCanceledException">The user ended a prompt.</exception>
    public static byte[] Agree(IUserTerminal terminal) =>
        terminal.Ask("Generate a strong passphrase for you?", onEnter: true) ? Generate(terminal) : Choose(terminal);

    private static byte[] Generate(IUserTerminal terminal)
    {
        var passphrase = PassphraseGenerator.Generate();
        try
        {
            terminal.WriteLine("");
            terminal.WriteLine("Your passphrase:");
            terminal.WriteLine("");
            terminal.WriteSecretLine(passphrase);
            terminal.WriteLine("");
            terminal.WriteParagraph("Save it in your password manager or write it on paper now. It is not shown again.");
            ConfirmSaved(
                terminal,
                "Type the passphrase to confirm that you saved it: ",
                "That is not the passphrase above.",
                typed => CryptographicOperations.FixedTimeEquals(typed, passphrase));
            return passphrase;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(passphrase);
            throw;
        }
    }

    /// <summary>Asks for something that was just shown until the user types it.</summary>
    public static void ConfirmSaved(IUserTerminal terminal, string prompt, string mismatch, Func<byte[], bool> isRight)
    {
        while (true)
        {
            var typed = terminal.ReadSecret(prompt);
            try
            {
                if (isRight(typed))
                {
                    return;
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(typed);
            }

            terminal.WriteParagraph($"{mismatch} Try again, or press Ctrl-C to stop.");
        }
    }

    private static byte[] Choose(IUserTerminal terminal)
    {
        terminal.WriteParagraph(
            "Use six or more random words, or a long random text. Someone who copies the vault can try passphrases for as "
            + "long as they like.");
        while (true)
        {
            var typed = terminal.ReadSecret("New passphrase: ");
            var isAccepted = false;
            try
            {
                if (ProblemOf(typed) is { } problem)
                {
                    terminal.WriteParagraph($"{problem} Try again, or press Ctrl-C to stop.");
                    continue;
                }

                var repeated = terminal.ReadSecret("Type it again: ");
                isAccepted = CryptographicOperations.FixedTimeEquals(typed, repeated);
                CryptographicOperations.ZeroMemory(repeated);
                if (isAccepted)
                {
                    return typed;
                }

                terminal.WriteLine("The two entries differ. Start again, or press Ctrl-C to stop.");
            }
            finally
            {
                if (!isAccepted)
                {
                    CryptographicOperations.ZeroMemory(typed);
                }
            }
        }
    }

    private static string? ProblemOf(ReadOnlySpan<byte> passphrase) =>
        passphrase.ContainsAnyInRange((byte)0x00, (byte)0x1F) || passphrase.Contains((byte)0x7F)
            ? "That contains an arrow key or another key that is not text."
            : PassphraseStrength.IsSufficient(passphrase) ? null
            : "That is too easy to guess. Make it longer, with words that do not belong together.";
}
