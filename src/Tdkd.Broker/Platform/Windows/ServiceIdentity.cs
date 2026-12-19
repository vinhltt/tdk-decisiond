using System.ComponentModel;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;
using Tdkd.Vault;

namespace Tdkd.Broker.Platform.Windows;

/// <summary>What opens the vault of the service, as it is kept between two starts.</summary>
[SupportedOSPlatform("windows")]
internal static class ServiceIdentity
{
    /// <summary>Encrypts the identity, and decrypts it once as a check, because one that does not open would lose the vault.</summary>
    /// <exception cref="CommandException">This machine cannot encrypt.</exception>
    public static byte[] Wrap(ReadOnlySpan<byte> identity)
    {
        byte[]? opened = null;
        try
        {
            var encrypted = MachineEncryption.Encrypt(identity);
            opened = MachineEncryption.Decrypt(encrypted);
            return CryptographicOperations.FixedTimeEquals(opened, identity)
                ? encrypted
                : throw new CommandException(
                    "Windows encrypted the identity that opens the vault, but did not decrypt it again. Nothing was stored.",
                    ExitCodes.InternalError);
        }
        catch (Win32Exception exception)
        {
            throw new CommandException(
                $"Windows could not encrypt the identity that opens the vault: {exception.Message}. Nothing was stored.",
                ExitCodes.InternalError);
        }
        finally
        {
            SecretBytes.Zero(opened);
        }
    }

    /// <returns>A pinned buffer that the caller zeroes.</returns>
    /// <exception cref="CommandException">There is no identity, or this machine cannot decrypt it.</exception>
    public static byte[] Read(string path)
    {
        try
        {
            return MachineEncryption.Decrypt(SecretFile.Read(path));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new CommandException(
                $"The identity that opens the vault of the service is missing. {StartOver}", ExitCodes.InternalError);
        }
        catch (Win32Exception exception)
        {
            throw new CommandException(
                "This machine cannot decrypt the identity that opens the vault of the service, for example because Windows was "
                + $"installed again or the disk came from another machine ({exception.Message}). {StartOver}",
                ExitCodes.InternalError);
        }
    }

    private static string StartOver =>
        $"The vault cannot be opened without it. To start over, run '{ServicePlatform.AdministratorCommand("service uninstall")}', "
        + "let it delete the vault, install the service again and store your keys again.";
}
