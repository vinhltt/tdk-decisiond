using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Tdkd.TestSupport.Windows;

namespace Tdkd.TestSupport.Pty;

/// <summary>A pseudo console of Windows, which is what terminal programs and remote shells use.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsPty : IPty
{
    // Wide enough that no line of a test is broken.
    private const uint Columns = 400;
    private const uint Rows = 100;

    public bool IsSupported => true;

    public async Task<PtyResult> RunAsync(PtyCommand command)
    {
        using var directory = new TemporaryDirectory();
        using var streams = command.RedirectStandardStreams ? new RedirectedStreams(directory) : null;
        using var console = new PseudoConsole();
        using var process = WindowsProcess.Start(
            command.FileName, command.Arguments, streams?.Handles ?? new StandardHandles(0, 0, 0), ConsoleKind.Shared,
            console.Handle, command.Environment, command.WorkingDirectory);

        // Only the program may keep the files open, so that they are complete when it ends.
        streams?.Dispose();

        var screen = new TerminalText();
        var steps = new Queue<PtyStep>(command.Steps);
        var typed = new ConcurrentQueue<string>();
        using var timeout = new CancellationTokenSource(command.Timeout);
        var showing = Task.Run(() => Drive(console, screen, steps, typed), CancellationToken.None);
        try
        {
            // A step that fails ends the wait as well, because nobody would type the rest.
            var exit = process.WaitForExitAsync(timeout.Token);
            if (await Task.WhenAny(exit, showing) == showing)
            {
                await showing;
            }

            await exit;
        }
        catch (Exception exception)
        {
            var report = exception is OperationCanceledException
                ? await HangReport.CreateAsync(process, console.Handle, typed) : "";
            process.Kill();
            console.Close();
            await showing.ContinueWith(_ => { }, TaskScheduler.Default);
            if (exception is not OperationCanceledException)
            {
                throw;
            }

            var waiting = steps.TryPeek(out var step) ? $"the text '{step.WaitFor}'" : "the program to end";
            throw new TimeoutException(
                $"Waited {command.Timeout} for {waiting}. The terminal shows:\n{screen}\n{report}"
                + $"Standard output: {streams?.ReadOutput()}\nStandard error: {streams?.ReadError()}");
        }

        // What the program showed last arrives before the console is gone.
        console.Close();
        await showing;
        return new PtyResult(
            process.ExitCode, screen.ToString(), streams?.ReadOutput() ?? "", streams?.ReadError() ?? "");
    }

    /// <summary>Shows everything until the console is closed, and types when the awaited text is there.</summary>
    private static void Drive(
        PseudoConsole console, TerminalText screen, Queue<PtyStep> steps, ConcurrentQueue<string> typed)
    {
        var elapsed = Stopwatch.StartNew();
        var decoder = Encoding.UTF8.GetDecoder();
        var bytes = new byte[4096];
        var characters = new char[4096];
        var searchFrom = 0;
        while (console.Read(bytes) is var count and > 0)
        {
            screen.Add(characters.AsSpan(0, decoder.GetChars(bytes, 0, count, characters, 0)));
            while (steps.TryPeek(out var step))
            {
                var shown = screen.ToString();
                var found = shown.IndexOf(step.WaitFor, searchFrom, StringComparison.Ordinal);
                if (found < 0)
                {
                    break;
                }

                searchFrom = found + step.WaitFor.Length;
                var input = step.ReadInput(shown[..searchFrom]);

                // The Enter key sends a carriage return here.
                input.AsSpan().Replace((byte)'\n', (byte)'\r');
                console.Type(input);
                typed.Enqueue($"{input.Length} bytes at '{step.WaitFor}' after {elapsed.ElapsedMilliseconds} ms");
                steps.Dequeue();
            }
        }
    }

    private sealed class PseudoConsole : IDisposable
    {
        private readonly FileStream _input;
        private readonly FileStream _output;
        private nint _handle;

        public PseudoConsole()
        {
            WindowsCalls.Require(WindowsCalls.CreatePipe(out var inputOfConsole, out var input, 0, 0));
            WindowsCalls.Require(WindowsCalls.CreatePipe(out var output, out var outputOfConsole, 0, 0));
            using (inputOfConsole)
            using (outputOfConsole)
            {
                Marshal.ThrowExceptionForHR(
                    WindowsCalls.CreatePseudoConsole((Rows << 16) | Columns, inputOfConsole, outputOfConsole, 0, out _handle));
            }

            _input = new FileStream(input, FileAccess.Write, bufferSize: 0);
            _output = new FileStream(output, FileAccess.Read, bufferSize: 0);
        }

        public nint Handle => _handle;

        /// <summary>Returns zero once the console is closed.</summary>
        public int Read(byte[] buffer)
        {
            try
            {
                return _output.Read(buffer);
            }
            catch (IOException)
            {
                return 0;
            }
        }

        public void Type(byte[] input) => _input.Write(input);

        /// <summary>Ends the programs that still use the console, and then what <see cref="Read"/> returns.</summary>
        public void Close()
        {
            if (Interlocked.Exchange(ref _handle, 0) is var handle and not 0)
            {
                WindowsCalls.ClosePseudoConsole(handle);
            }
        }

        public void Dispose()
        {
            Close();
            _input.Dispose();
            _output.Dispose();
        }
    }

    private sealed class RedirectedStreams : IDisposable
    {
        private readonly string _outputFile;
        private readonly string _errorFile;
        private readonly SafeFileHandle _input;
        private readonly SafeFileHandle _output;
        private readonly SafeFileHandle _error;

        public RedirectedStreams(TemporaryDirectory directory)
        {
            var inputFile = directory.PathOf("stdin");
            _outputFile = directory.PathOf("stdout");
            _errorFile = directory.PathOf("stderr");
            File.WriteAllBytes(inputFile, []);
            _input = File.OpenHandle(inputFile);
            _output = File.OpenHandle(_outputFile, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            _error = File.OpenHandle(_errorFile, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        }

        public StandardHandles Handles =>
            new(_input.DangerousGetHandle(), _output.DangerousGetHandle(), _error.DangerousGetHandle());

        // The program has ended, so the files are complete. A program that another test started at the same moment can still have
        // them open, because Windows hands every inheritable handle to every new program.
        public string ReadOutput() => SharedFile.ReadAllText(_outputFile);

        public string ReadError() => SharedFile.ReadAllText(_errorFile);

        public void Dispose()
        {
            _input.Dispose();
            _output.Dispose();
            _error.Dispose();
        }
    }
}
