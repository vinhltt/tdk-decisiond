using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Tdkd.Vault;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>Encrypts with a key that Windows keeps for this machine (DPAPI).</summary>
/// <remarks>
/// Every account of this machine can decrypt the result, so this protects a copy that leaves the machine and nothing else. The
/// access list of the file is what keeps other users out. The key of one account would be no help: an administrator has to open
/// the vault too, and cannot act as the account of the service.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static unsafe partial class MachineEncryption
{
    private const uint NeverAsk = 0x1; // CRYPTPROTECT_UI_FORBIDDEN
    private const uint ForThisMachine = 0x4; // CRYPTPROTECT_LOCAL_MACHINE

    /// <exception cref="Win32Exception">Windows could not encrypt it.</exception>
    public static byte[] Encrypt(ReadOnlySpan<byte> secret)
    {
        fixed (byte* pointer = secret)
        {
            var input = new Blob { Length = (uint)secret.Length, Content = pointer };
            Require(CryptProtectData(&input, null, null, 0, 0, NeverAsk | ForThisMachine, out var output));
            try
            {
                return output.ToSpan().ToArray();
            }
            finally
            {
                output.Free();
            }
        }
    }

    /// <returns>A pinned buffer that the caller zeroes.</returns>
    /// <exception cref="Win32Exception">This machine did not encrypt it, or it was changed.</exception>
    public static byte[] Decrypt(ReadOnlySpan<byte> encrypted)
    {
        fixed (byte* pointer = encrypted)
        {
            var input = new Blob { Length = (uint)encrypted.Length, Content = pointer };
            Require(CryptUnprotectData(&input, 0, null, 0, 0, NeverAsk, out var output));
            try
            {
                return SecretBytes.Copy(output.ToSpan());
            }
            finally
            {
                CryptographicOperations.ZeroMemory(output.ToSpan());
                output.Free();
            }
        }
    }

    private static void Require(int result)
    {
        if (result == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>DATA_BLOB</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public uint Length;
        public byte* Content;

        public readonly Span<byte> ToSpan() => new(Content, (int)Length);

        /// <summary>For one that Windows allocated. The runtime frees such memory with LocalFree, as the documentation asks.</summary>
        public readonly void Free() => Marshal.FreeHGlobal((nint)Content);
    }

    [LibraryImport("crypt32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int CryptProtectData(
        Blob* input, string? description, Blob* entropy, nint reserved, nint prompt, uint flags, out Blob output);

    [LibraryImport("crypt32", SetLastError = true)]
    private static partial int CryptUnprotectData(
        Blob* input, nint description, Blob* entropy, nint reserved, nint prompt, uint flags, out Blob output);
}
