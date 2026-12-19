using System.Text;

namespace Tdkd.TestSupport.Pty;

/// <summary>A program to run with a terminal of its own, and what to type there.</summary>
public sealed record PtyCommand(string FileName, IReadOnlyList<string> Arguments)
{
    /// <summary>Typed in order; each step waits for its own text first.</summary>
    public IReadOnlyList<PtyStep> Steps { get; init; } = [];

    /// <summary>Added to this process's environment; a null value removes the variable.</summary>
    public IReadOnlyDictionary<string, string?> Environment { get; init; } = new Dictionary<string, string?>();

    public string? WorkingDirectory { get; init; }

    /// <summary>
    /// Takes standard input from an empty file and collects standard output and error separately from the terminal. The
    /// program still has the terminal, as when a secret manager or a shell pipeline starts it.
    /// </summary>
    public bool RedirectStandardStreams { get; init; }

    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(60);

    /// <inheritdoc cref="ProcessOptions.KeepsLoginSession"/>
    public bool KeepsLoginSession { get; init; }
}

/// <summary>Waits until the terminal shows a text, then types.</summary>
/// <remarks>
/// Waiting matters: the terminal echoes whatever arrives before the program turns echo off, and the secret would then appear
/// in the result although the program did nothing wrong.
/// </remarks>
public sealed class PtyStep
{
    private readonly Func<string, byte[]> _read;

    private PtyStep(string waitFor, Func<string, byte[]> read)
    {
        WaitFor = waitFor;
        _read = read;
    }

    public string WaitFor { get; }

    /// <summary>Types the content of a file and Enter. A secret is passed this way, never as an argument.</summary>
    public static PtyStep TypeFile(string waitFor, string file) => new(waitFor, _ => [.. File.ReadAllBytes(file), (byte)'\n']);

    /// <summary>Types text that is not secret, exactly as given. Use <c>\n</c> for Enter and <c>\u0003</c> for Ctrl-C.</summary>
    public static PtyStep TypeText(string waitFor, string text) => new(waitFor, _ => Encoding.UTF8.GetBytes(text));

    /// <summary>
    /// Types what depends on the text the program showed, such as a generated passphrase that has to be repeated.
    /// </summary>
    /// <param name="answer">Gets everything shown so far, <paramref name="waitFor"/> included, and returns what to type.</param>
    public static PtyStep TypeFromScreen(string waitFor, Func<string, string> answer) =>
        new(waitFor, screen => Encoding.UTF8.GetBytes(answer(screen)));

    internal byte[] ReadInput(string screen) => _read(screen);
}

/// <param name="Screen">Everything the terminal showed, with its own line ends (<c>\r\n</c>).</param>
/// <param name="StandardOutput">Empty unless <see cref="PtyCommand.RedirectStandardStreams"/> is set.</param>
/// <param name="StandardError">Empty unless <see cref="PtyCommand.RedirectStandardStreams"/> is set.</param>
public sealed record PtyResult(int ExitCode, string Screen, string StandardOutput, string StandardError);
