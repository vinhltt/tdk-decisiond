using System.Security.Cryptography;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Broker.Commands;

/// <summary>Questions that several commands ask at the terminal.</summary>
internal static class TerminalQuestions
{
    /// <summary>Shows an explanation, broken between words.</summary>
    public static void WriteParagraph(this IUserTerminal terminal, string text)
    {
        foreach (var line in WrappedText.Lines(text))
        {
            terminal.WriteLine(line);
        }
    }

    /// <summary>Asks until the answer is yes or no. Enter alone gives <paramref name="onEnter"/>.</summary>
    public static bool Ask(this IUserTerminal terminal, string question, bool onEnter)
    {
        while (true)
        {
            switch (terminal.ReadLine($"{question} {(onEnter ? "[Y/n]" : "[y/N]")} ").Trim().ToUpperInvariant())
            {
                case "":
                    return onEnter;
                case "Y" or "YES":
                    return true;
                case "N" or "NO":
                    return false;
                default:
                    terminal.WriteLine("Please answer y or n.");
                    break;
            }
        }
    }

    /// <summary>Goes on only after an explicit yes.</summary>
    /// <exception cref="OperationCanceledException">The user did not agree.</exception>
    public static void RequireConsent(this IUserTerminal terminal, string question)
    {
        if (!terminal.Ask(question, onEnter: false))
        {
            throw new OperationCanceledException("The user did not agree");
        }
    }

    /// <summary>
    /// Asks for a provider key until it has a form that can be sent, so that a bad paste shows up here and not at the next
    /// unlock. The caller owns the buffer and zeroes it.
    /// </summary>
    /// <returns>The key, or null when the user only pressed Enter and <paramref name="optional"/> is set.</returns>
    public static byte[]? ReadKey(this IUserTerminal terminal, string prompt, bool optional = false)
    {
        while (true)
        {
            var typed = terminal.ReadSecret(prompt);
            if (typed.Length == 0 && optional)
            {
                return null;
            }

            try
            {
                // The daemon builds the header with the same call, so both apply one rule.
                AuthHeaderText.Create(AuthHeader.Bearer, typed).Dispose();
                return typed;
            }
            catch (FormatException exception)
            {
                CryptographicOperations.ZeroMemory(typed);
                terminal.WriteParagraph($"{exception.Message}. Paste only the key itself, or press Ctrl-C to stop.");
            }
        }
    }
}
