using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Vault;

namespace Tdkd.Broker.KeySources.Helper;

/// <summary>One run of a helper program. It ends with the helper's success, or with the helper and its children killed.</summary>
/// <remarks>
/// <see cref="System.Diagnostics.Process"/> does not fit: it buffers the output in memory that nobody overwrites, it cannot
/// start a new session, and it makes the path of the descriptor the program's own name, which programs that go by several
/// names depend on.
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed unsafe class HelperProcess : IDisposable
{
    private const string Nothing = "/dev/null";

    private static readonly TimeSpan ExitCheckInterval = TimeSpan.FromMilliseconds(5);

    /// <summary>A killed process ends at once, unless the kernel itself is stuck in it.</summary>
    private static readonly TimeSpan KillTime = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly List<PosixSignalRegistration> _signals = [];
    private int _output = -1;
    private int _process;

    private HelperProcess()
    {
    }

    /// <summary>Runs the program and returns what it printed, without one line end, in a pinned buffer.</summary>
    /// <exception cref="HelperException">The program did not deliver one key in time.</exception>
    public static byte[] ReadKey(
        VerifiedProgram program, NativeTextArray arguments, NativeTextArray environment, TimeSpan timeout)
    {
        var deadline = new Deadline(timeout);

        // One byte for the line end, and one that shows that there was more.
        var output = SecretBytes.Allocate(AuthHeaderText.MaxKeyBytes + 2);
        try
        {
            using var helper = new HelperProcess();
            helper.Start(program, arguments, environment);
            var length = helper.ReadOutput(output, deadline);
            helper.WaitForSuccess(deadline);

            if (length > 0 && output[length - 1] == '\n')
            {
                length--;
            }

            return length switch
            {
                0 => throw new HelperException("printed nothing"),
                > AuthHeaderText.MaxKeyBytes => throw TooMuchOutput(),
                _ => SecretBytes.Copy(output.AsSpan(0, length)),
            };
        }
        finally
        {
            SecretBytes.Zero(output);
        }
    }

    public void Dispose()
    {
        if (_process != 0)
        {
            Kill();
            for (var deadline = new Deadline(KillTime); !TryCollect(out _) && !deadline.HasPassed;)
            {
                Thread.Sleep(ExitCheckInterval);
            }
        }

        _signals.ForEach(signal => signal.Dispose());
        if (_output >= 0)
        {
            _ = HelperLibC.close(_output);
        }
    }

    private static HelperException TooMuchOutput() => new(string.Create(
        CultureInfo.InvariantCulture, $"printed more than a key of {AuthHeaderText.MaxKeyBytes} characters"));

    private void Start(VerifiedProgram program, NativeTextArray arguments, NativeTextArray environment)
    {
        // The helper is in a session of its own, so Ctrl-C reaches only the broker, which would leave the helper behind. The
        // broker still ends as usual afterwards.
        foreach (var signal in (PosixSignal[])[PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT])
        {
            _signals.Add(PosixSignalRegistration.Create(signal, _ => Kill()));
        }

        KeepDescriptorsFromChildren();
        var ends = stackalloc int[2];
        if (HelperLibC.pipe2(ends, HelperLibC.CloseOnExec) != 0)
        {
            throw new HelperException($"could not be started: {HelperLibC.LastError}");
        }

        _output = ends[0];
        try
        {
            lock (_gate)
            {
                program.CheckStillHeld();
                _process = Spawn(program.ExecutablePath, arguments, environment, ends[1]);
            }
        }
        finally
        {
            // The helper has its own copy. With this one open, its output would never end.
            _ = HelperLibC.close(ends[1]);
        }
    }

    /// <summary>
    /// Starts the program with no input, its output going to <paramref name="output"/>, and its error messages dropped. They
    /// may quote a secret, and whatever started the broker may record them.
    /// </summary>
    private static int Spawn(string path, NativeTextArray arguments, NativeTextArray environment, int output)
    {
        var actions = stackalloc ulong[HelperLibC.SpawnStateSize / sizeof(ulong)];
        var attributes = stackalloc ulong[HelperLibC.SpawnStateSize / sizeof(ulong)];
        var signals = stackalloc ulong[HelperLibC.SignalSetSize / sizeof(ulong)];

        Check(HelperLibC.posix_spawn_file_actions_init(actions));
        Check(HelperLibC.posix_spawnattr_init(attributes));
        try
        {
            Check(HelperLibC.posix_spawn_file_actions_adddup2(actions, output, 1));
            Check(HelperLibC.posix_spawn_file_actions_addopen(actions, 0, Nothing, HelperLibC.ReadWrite, 0));
            Check(HelperLibC.posix_spawn_file_actions_addopen(actions, 2, Nothing, HelperLibC.ReadWrite, 0));

            // The runtime ignores some signals, and a child would go on ignoring them.
            _ = HelperLibC.sigfillset(signals);
            Check(HelperLibC.posix_spawnattr_setsigdefault(attributes, signals));
            _ = HelperLibC.sigemptyset(signals);
            Check(HelperLibC.posix_spawnattr_setsigmask(attributes, signals));

            // A new session has no terminal, so the helper cannot read what the user types there, and it is a process group
            // of its own, which can be killed as a whole.
            Check(HelperLibC.posix_spawnattr_setflags(
                attributes,
                HelperLibC.SpawnNewSession | HelperLibC.SpawnDefaultSignals | HelperLibC.SpawnSignalMask));

            Check(HelperLibC.posix_spawn(
                out var process, path, actions, attributes, arguments.Pointers, environment.Pointers));
            return process;
        }
        finally
        {
            _ = HelperLibC.posix_spawnattr_destroy(attributes);
            _ = HelperLibC.posix_spawn_file_actions_destroy(actions);
        }

        static void Check(int error)
        {
            if (error != 0)
            {
                throw new HelperException($"could not be started: {Marshal.GetPInvokeErrorMessage(error)}");
            }
        }
    }

    /// <summary>
    /// Marks every descriptor of this process as not inherited. The runtime does that for its own, but whatever started the
    /// broker may have passed on others.
    /// </summary>
    private static void KeepDescriptorsFromChildren()
    {
        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries("/proc/self/fd"))
            {
                if (int.TryParse(Path.GetFileName(entry), CultureInfo.InvariantCulture, out var descriptor) && descriptor > 2)
                {
                    // Fails only for the descriptor of this enumeration, when it is closed by now.
                    _ = HelperLibC.fcntl(descriptor, HelperLibC.SetDescriptorFlags, HelperLibC.CloseDescriptorOnExec);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new HelperException("was not started, because the broker cannot list what the helper would inherit");
        }
    }

    /// <summary>Reads until the helper, and every process it passed its output to, has closed it.</summary>
    private int ReadOutput(byte[] buffer, Deadline deadline)
    {
        var length = 0;
        while (true)
        {
            var wait = new HelperLibC.PollDescriptor { Descriptor = _output, Wanted = HelperLibC.InputReady };
            var ready = HelperLibC.poll(ref wait, 1, deadline.RemainingMilliseconds);
            if (ready == 0 || (ready < 0 && deadline.HasPassed))
            {
                throw deadline.Missed();
            }

            var count = ready < 0 ? -1 : HelperLibC.read(_output, ref buffer[length], (nuint)(buffer.Length - length));
            if (count < 0)
            {
                if (Marshal.GetLastPInvokeError() != HelperLibC.Interrupted)
                {
                    throw new HelperException($"printed something that cannot be read: {HelperLibC.LastError}");
                }

                continue;
            }

            if (count == 0)
            {
                return length;
            }

            length += (int)count;
            if (length == buffer.Length)
            {
                throw TooMuchOutput();
            }
        }
    }

    private void WaitForSuccess(Deadline deadline)
    {
        int? status;
        while (!TryCollect(out status))
        {
            if (deadline.HasPassed)
            {
                throw deadline.Missed();
            }

            Thread.Sleep(ExitCheckInterval);
        }

        if (status is null)
        {
            throw new HelperException("ended, but the system does not tell whether it succeeded");
        }

        var signal = status.Value & 0x7F;
        var exitCode = (status.Value >> 8) & 0xFF;
        if (signal != 0 || exitCode != 0)
        {
            throw new HelperException(
                (signal != 0 ? $"was ended by signal {signal}" : $"failed with exit code {exitCode}")
                + ". Run it yourself to see its messages; they are not shown here.");
        }
    }

    /// <summary>Returns true once the helper has ended; its process id means nothing from then on.</summary>
    /// <param name="status">How it ended, or null when someone else collected it.</param>
    private bool TryCollect(out int? status)
    {
        lock (_gate)
        {
            var collected = HelperLibC.waitpid(_process, out var value, HelperLibC.NoWait);
            status = collected > 0 ? value : null;
            if (collected == 0 || (collected < 0 && Marshal.GetLastPInvokeError() == HelperLibC.Interrupted))
            {
                return false;
            }

            _process = 0;
            return true;
        }
    }

    /// <summary>Ends the helper and the processes it started, as long as it was not collected.</summary>
    private void Kill()
    {
        lock (_gate)
        {
            if (_process != 0)
            {
                _ = HelperLibC.kill(-_process, HelperLibC.KillSignal);
            }
        }
    }

    private readonly struct Deadline(TimeSpan timeout)
    {
        private readonly long _end = Environment.TickCount64 + (long)timeout.TotalMilliseconds;

        public bool HasPassed => Environment.TickCount64 >= _end;

        public int RemainingMilliseconds => (int)Math.Clamp(_end - Environment.TickCount64, 0, int.MaxValue);

        public HelperException Missed() => new(string.Create(
            CultureInfo.InvariantCulture, $"did not finish within {timeout.TotalSeconds:0.#} seconds, so it was stopped"));
    }
}
