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
}

/// <summary>Waits until the terminal shows a text, then types.</summary>
/// <remarks>
/// Waiting matters: the terminal echoes whatever arrives before the program turns echo off, and the secret would then appear
/// in the result although the program did nothing wrong.
/// </remarks>
public sealed class PtyStep
{
    private readonly Func<byte[]> _read;

    private PtyStep(string waitFor, Func<byte[]> read)
    {
        WaitFor = waitFor;
        _read = read;
    }

    public string WaitFor { get; }

    /// <summary>Types the content of a file and Enter. A secret is passed this way, never as an argument.</summary>
    public static PtyStep TypeFile(string waitFor, string file) => new(waitFor, () => [.. File.ReadAllBytes(file), (byte)'\n']);

    /// <summary>Types text that is not secret, exactly as given. Use <c>\n</c> for Enter and <c>\u0003</c> for Ctrl-C.</summary>
    public static PtyStep TypeText(string waitFor, string text) => new(waitFor, () => Encoding.UTF8.GetBytes(text));

    internal byte[] ReadInput() => _read();
}

/// <param name="Screen">Everything the terminal showed, with its own line ends (<c>\r\n</c>).</param>
/// <param name="StandardOutput">Empty unless <see cref="PtyCommand.RedirectStandardStreams"/> is set.</param>
/// <param name="StandardError">Empty unless <see cref="PtyCommand.RedirectStandardStreams"/> is set.</param>
public sealed record PtyResult(int ExitCode, string Screen, string StandardOutput, string StandardError);
