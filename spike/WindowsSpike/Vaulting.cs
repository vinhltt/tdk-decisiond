using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Tdkd.Vault;

namespace WindowsSpike;

/// <summary>The real vault, and its main identity wrapped by the data protection of the system.</summary>
internal static unsafe class Vaulting
{
    private const uint NoPrompt = 1;
    private const uint AnyAccountOfTheMachine = 4;

    private static string MachineBlob => Path.Combine(ServiceHost.Root, "identity.machine");

    private static string AccountBlob => Path.Combine(ServiceHost.Root, "identity.account");

    private static VaultStore Store => new(ServiceHost.Root, Path.Combine(ServiceHost.Root, "state"));

    public static byte[] Protect(ReadOnlySpan<byte> secret, bool forMachine) => Transform(secret, forMachine, isProtecting: true);

    public static byte[] Unprotect(ReadOnlySpan<byte> blob) => Transform(blob, false, isProtecting: false);

    private static byte[] Transform(ReadOnlySpan<byte> input, bool forMachine, bool isProtecting)
    {
        fixed (byte* data = input)
        {
            var source = new Native.DataBlob { Size = (uint)input.Length, Data = data };
            Native.DataBlob target;
            var result = isProtecting
                ? Native.CryptProtectData(&source, 0, 0, 0, 0, NoPrompt | (forMachine ? AnyAccountOfTheMachine : 0), &target)
                : Native.CryptUnprotectData(&source, 0, 0, 0, 0, NoPrompt, &target);
            if (result == 0)
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            }

            var output = new Span<byte>(target.Data, (int)target.Size);
            var copy = SecretBytes.Copy(output);
            CryptographicOperations.ZeroMemory(output);
            _ = Native.LocalFree((nint)target.Data);
            return copy;
        }
    }

    /// <summary>What an administrator does once: create the vault and leave the identity for the service.</summary>
    public static int Provision(Arguments arguments, Report report)
    {
        using var vault = Store.CreateWithIdentity(withRecovery: true);
        File.WriteAllBytes(MachineBlob, Protect(vault.Identity, forMachine: true));
        report.Add("provision.identity", $"{vault.Identity!.Length} bytes, hash {Sentinel.HashOf(vault.Identity)}");
        report.Add("provision.generation", vault.Session.CheckRollback().Generation);
        return 0;
    }

    public static void OpenAsService(Report report)
    {
        report.Try("service.identity-for-machine", () => Open(MachineBlob));
        if (File.Exists(AccountBlob))
        {
            report.Try("service.identity-for-account-after-restart", () => Open(AccountBlob));
        }
        else
        {
            report.Try("service.identity-for-account-first-start", () =>
            {
                var identity = Unprotect(File.ReadAllBytes(MachineBlob));
                File.WriteAllBytes(AccountBlob, Protect(identity, forMachine: false));
                return Open(AccountBlob);
            });
        }
    }

    private static string Open(string blob)
    {
        var identity = Unprotect(File.ReadAllBytes(blob));
        using var session = Store.OpenWithIdentity(identity);
        return $"hash {Sentinel.HashOf(identity)}, vault opens, generation {session.CheckRollback().Generation}";
    }

    /// <summary>Tries to unwrap a copy of a blob as whoever runs this.</summary>
    public static int UnwrapCopy(Arguments arguments, Report report)
    {
        foreach (var name in (string[])["identity.machine", "identity.account"])
        {
            report.Try($"unwrap.{name}", () =>
            {
                var identity = Unprotect(File.ReadAllBytes(Path.Combine(arguments.Require("folder"), name)));
                return $"UNWRAPPED, hash {Sentinel.HashOf(identity)}";
            });
        }

        report.Try("unwrap.own-round-trip", () =>
        {
            byte[] sample = [1, 2, 3];
            return Unprotect(Protect(sample, forMachine: false)).AsSpan().SequenceEqual(sample) ? "ok" : "different";
        });
        return 0;
    }

    /// <summary>Everything the vault needs from the platform, in a folder of its own.</summary>
    public static int Check(Arguments arguments, Report report)
    {
        report.Add("chacha20poly1305.supported", ChaCha20Poly1305.IsSupported);
        report.Add("aesgcm.supported", AesGcm.IsSupported);
        report.Add("dynamic-code", System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported);
        report.Add("system", $"{RuntimeInformation.OSDescription}, {RuntimeInformation.RuntimeIdentifier}");
        report.Try("chacha20poly1305.round-trip", () =>
        {
            var key = RandomNumberGenerator.GetBytes(32);
            var nonce = new byte[12];
            byte[] text = [1, 2, 3, 4];
            var cipher = new byte[4];
            var tag = new byte[16];
            var back = new byte[4];
            using var algorithm = new ChaCha20Poly1305(key);
            algorithm.Encrypt(nonce, text, cipher, tag);
            algorithm.Decrypt(nonce, cipher, tag, back);
            return back.AsSpan().SequenceEqual(text) ? "ok" : "different";
        });
        var folder = Path.Combine(Path.GetTempPath(), $"spike-vault-{Guid.NewGuid():N}");
        report.Try("vault.create-and-open", () =>
        {
            var store = new VaultStore(folder, Path.Combine(folder, "state"));
            var passphrase = "sample passphrase of a test"u8.ToArray();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            store.Create(passphrase, withRecovery: true).Dispose();
            var created = clock.ElapsedMilliseconds;
            using var session = store.Open(passphrase);
            session.Save(session.Payload);
            return $"ok, create {created} ms, open and save {clock.ElapsedMilliseconds - created} ms, generation {session.CheckRollback().Generation}";
        });
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }

        return 0;
    }
}
