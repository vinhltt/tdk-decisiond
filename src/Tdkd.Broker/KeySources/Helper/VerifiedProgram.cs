using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;
using Tdkd.Broker.Hardening;

namespace Tdkd.Broker.KeySources.Helper;

/// <summary>
/// A helper program whose content was compared with the vault, and that stays the same until it runs.
/// </summary>
/// <remarks>
/// <para>
/// The file is opened once. Its content is read through that descriptor and the same descriptor is executed, so a file that
/// is put at the path in the meantime is never started.
/// </para>
/// <para>
/// That alone does not stop someone from overwriting the file in place, which the user's own processes may do with a file
/// the user owns. So the descriptor also holds a read lease: the kernel grants it only when nobody has the file open for
/// writing, and makes everyone who wants to write wait while it is held. A file that this user cannot change needs none.
/// </para>
/// </remarks>
[SupportedOSPlatform("linux")]
internal sealed class VerifiedProgram : IDisposable
{
    private const int BlockSize = 64 * 1024;

    private readonly SafeFileHandle _file;
    private bool _leased;

    private VerifiedProgram(SafeFileHandle file) => _file = file;

    /// <summary>The path that stands for the open file, whatever its own path leads to by now.</summary>
    public string ExecutablePath => DescriptorPath(_file);

    /// <param name="path">Absolute path of a program file. A link is followed; what it leads to is checked.</param>
    /// <param name="sha256">Lower-case hex SHA-256 that the content must have.</param>
    /// <exception cref="HelperException">The file is not the program that was recorded, or could stop being it.</exception>
    public static VerifiedProgram Open(string path, string sha256)
    {
        if (!Path.IsPathFullyQualified(path))
        {
            throw new HelperException("has no absolute path");
        }

        // Non-blocking, because opening a named pipe would otherwise wait for someone to write to it.
        var descriptor = HelperLibC.open(
            path, HelperLibC.CloseOnExec | HelperLibC.NonBlocking | HelperLibC.NoControllingTerminal);
        if (descriptor < 0)
        {
            throw new HelperException($"cannot be opened: {HelperLibC.LastError}");
        }

        var program = new VerifiedProgram(new SafeFileHandle(descriptor, ownsHandle: true));
        try
        {
            program.HoldContent();
            program.CheckContent(sha256);
            return program;
        }
        catch
        {
            program.Dispose();
            throw;
        }
    }

    /// <summary>Call it right before the program is started.</summary>
    /// <exception cref="HelperException">Someone asked to write to the file since it was checked.</exception>
    public void CheckStillHeld()
    {
        if (_leased && HelperLibC.fcntl(_file, HelperLibC.GetLease, 0) != HelperLibC.ReadLease)
        {
            throw new HelperException("is being changed by another process");
        }
    }

    /// <summary>Lets others write to the file again. Dispose it only after the program has ended.</summary>
    public void Dispose() => _file.Dispose();

    private void HoldContent()
    {
        if (HelperLibC.Describe(_file) is not { IsRegular: true } status)
        {
            throw new HelperException("is not a regular file");
        }

        // The kernel tells the holder of a lease that someone wants to write. Its default signal for that would end the
        // broker; this one is ignored unless a program asks for it.
        if (HelperLibC.fcntl(_file, HelperLibC.SetOwnerSignal, HelperLibC.UrgentDataSignal) == 0
            && HelperLibC.fcntl(_file, HelperLibC.SetLease, HelperLibC.ReadLease) == 0)
        {
            _leased = true;
            return;
        }

        if (Marshal.GetLastPInvokeError() == HelperLibC.TryAgain)
        {
            throw new HelperException("is open for writing in another process, so its content may change after the check");
        }

        // Only the owner gets a lease. A program of the system belongs to root, and then this user cannot write to it either.
        if (status.Owner == LinuxProcess.EffectiveUserId
            || HelperLibC.access(DescriptorPath(_file), HelperLibC.MayWrite) == 0)
        {
            throw new HelperException(
                "may be changed by your other processes after the check, and the system offers no protection against that "
                + "here. Use a copy that belongs to root.");
        }
    }

    private void CheckContent(string sha256)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block = new byte[BlockSize];
        var isScript = false;
        long offset = 0;
        try
        {
            int count;
            while ((count = RandomAccess.Read(_file, block, offset)) > 0)
            {
                isScript |= offset == 0 && block.AsSpan(0, count).StartsWith("#!"u8);
                hash.AppendData(block, 0, count);
                offset += count;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new HelperException($"cannot be read: {exception.GetType().Name}");
        }

        if (Convert.ToHexStringLower(hash.GetHashAndReset()) != sha256)
        {
            throw new HelperException(
                "is not the one that was recorded in the vault: its content is different. If you updated it, check it and add "
                + "the key again.");
        }

        // The kernel would start the interpreter that the first line names, which nobody checked, and the interpreter would
        // open the script once more by its path.
        if (isScript)
        {
            throw new HelperException(
                "is a script, and the check would not cover the interpreter that runs it. Add the interpreter as the helper "
                + "and the script as its argument; only the interpreter is checked then.");
        }
    }

    private static string DescriptorPath(SafeFileHandle file) => $"/proc/self/fd/{file.DangerousGetHandle()}";
}
