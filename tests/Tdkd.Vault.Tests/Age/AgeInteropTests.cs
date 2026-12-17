using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.Vault.Age;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;

namespace Tdkd.Vault.Tests.Age;

/// <summary>
/// Exchanges files with the reference program <c>age</c> in both directions. The tests skip themselves where it is not
/// installed, unless TDKD_REQUIRE_AGE=1 says that it has to be there.
/// </summary>
[Trait("Category", "AgeInterop")]
public sealed class AgeInteropTests : IDisposable
{
    private const string PassphrasePrompt = "Enter passphrase: ";

    private readonly TemporaryDirectory _directory = new();

    public AgeInteropTests()
    {
        var isInstalled = new[] { "age", "age-keygen" }.All(IsOnPath);
        Assert.SkipUnless(
            isInstalled || Environment.GetEnvironmentVariable("TDKD_REQUIRE_AGE") == "1", "The age program is not installed");
    }

    public void Dispose() => _directory.Dispose();

    [Fact]
    public async Task Age_opens_a_file_for_recipients()
    {
        using var identity = AgeIdentity.Generate();
        using var other = AgeIdentity.Generate();
        var content = RandomNumberGenerator.GetBytes(200_000);
        var identityFile = Write("identity.txt", identity.ToText());
        var file = Write("content.age", AgeFile.Encrypt(content, [other.Recipient(), identity.Recipient()]));

        await RunAsync("age", "-d", "-i", identityFile, "-o", PathOf("content"), file);

        Assert.Equal(content, File.ReadAllBytes(PathOf("content")));
    }

    [Fact]
    public async Task A_file_from_age_opens_with_an_identity_of_either_program()
    {
        using var own = AgeIdentity.Generate();
        var keygen = await RunAsync("age-keygen");
        var line = keygen.StandardOutput.Split('\n').Single(line => line.StartsWith("AGE-SECRET-KEY-1", StringComparison.Ordinal));
        Assert.True(AgeIdentity.TryParse(Encoding.ASCII.GetBytes(line), out var foreign));
        using (foreign)
        {
            // The recipient that age-keygen prints has to be the one this code computes.
            Assert.Contains(AgeIdentityTests.RecipientTextOf(foreign), keygen.StandardOutput);

            var content = RandomNumberGenerator.GetBytes(200_000);
            await RunAsync(
                "age", "-r", AgeIdentityTests.RecipientTextOf(own), "-r", AgeIdentityTests.RecipientTextOf(foreign),
                "-o", PathOf("content.age"), Write("content", content));

            Assert.Equal(content, AgeFile.Decrypt(File.ReadAllBytes(PathOf("content.age")), own));
            Assert.Equal(content, AgeFile.Decrypt(File.ReadAllBytes(PathOf("content.age")), foreign));
        }
    }

    [Fact]
    public async Task Age_refuses_a_changed_file()
    {
        using var identity = AgeIdentity.Generate();
        var identityFile = Write("identity.txt", identity.ToText());
        var content = AgeFile.Encrypt(new byte[100], [identity.Recipient()]);
        content[^1] ^= 1;

        var result = await ProcessRunner.RunAsync("age", ["-d", "-i", identityFile, Write("changed.age", content)]);

        Assert.NotEqual(0, result.ExitCode);
    }

    [Fact]
    public async Task A_passphrase_file_from_age_opens()
    {
        SkipWithoutTerminal();
        var passphraseFile = Write("passphrase", VaultSandbox.Passphrase);
        var content = RandomNumberGenerator.GetBytes(1000);

        await RunInTerminalAsync(
            [PtyStep.TypeFile("secure one): ", passphraseFile), PtyStep.TypeFile("Confirm passphrase: ", passphraseFile)],
            "-p", "-o", PathOf("content.age"), Write("content", content));

        var file = File.ReadAllBytes(PathOf("content.age"));
        Assert.Equal(content, AgeFile.DecryptWithPassphrase(file, VaultSandbox.Passphrase, VaultStore.WorkFactor));
        var exception = Assert.Throws<AgeException>(
            () => AgeFile.DecryptWithPassphrase(file, VaultSandbox.OtherPassphrase, VaultStore.WorkFactor));
        Assert.Equal(AgeError.NoMatch, exception.Error);
    }

    [Fact]
    public async Task Age_opens_a_passphrase_file_with_the_right_passphrase_only()
    {
        SkipWithoutTerminal();
        var content = RandomNumberGenerator.GetBytes(1000);
        var file = Write("content.age", AgeFile.EncryptWithPassphrase(content, VaultSandbox.Passphrase, VaultStore.WorkFactor));

        await RunInTerminalAsync(
            [PtyStep.TypeFile(PassphrasePrompt, Write("right", VaultSandbox.Passphrase))], "-d", "-o", PathOf("content"), file);
        var wrong = await PtyHarness.RunAsync(new PtyCommand("age", ["-d", file])
        {
            Steps = [PtyStep.TypeFile(PassphrasePrompt, Write("wrong", VaultSandbox.OtherPassphrase))],
        });

        Assert.Equal(content, File.ReadAllBytes(PathOf("content")));
        Assert.NotEqual(0, wrong.ExitCode);
    }

    /// <summary>The way out when <c>tdkd-broker</c> is gone: only the recovery key and the standard program.</summary>
    [Fact]
    public async Task Age_opens_a_vault_with_the_recovery_key()
    {
        var key = SentinelKey.Create();
        var store = new VaultStore(PathOf("data"), PathOf("state"));
        string recoveryFile;
        using (var vault = store.Create(VaultSandbox.Passphrase, withRecovery: true))
        {
            recoveryFile = Write("recovery.txt", vault.RecoveryKey);
            vault.Session.Payload.Profiles.Add(VaultSandbox.ProfileWith("sample-dev", key));
            vault.Session.Save(vault.Session.Payload);
        }

        Assert.Equal(key.Value, await ReadKeyAsync(recoveryFile));

        // The recovery key has to keep working after the passphrase was changed.
        using (var session = store.Open(VaultSandbox.Passphrase))
        {
            session.ChangePassphrase(VaultSandbox.OtherPassphrase);
        }

        Assert.Equal(key.Value, await ReadKeyAsync(recoveryFile));

        async Task<string?> ReadKeyAsync(string identityFile)
        {
            var result = await RunAsync("age", "-d", "-i", identityFile, PathOf("data", "vault.age"));
            return KeyIn(result.StandardOutput);
        }
    }

    [Fact]
    public async Task Age_opens_a_vault_with_the_passphrase()
    {
        SkipWithoutTerminal();
        var key = SentinelKey.Create();
        var store = new VaultStore(PathOf("data"), PathOf("state"));
        using (var vault = store.Create(VaultSandbox.Passphrase, withRecovery: false))
        {
            vault.Session.Payload.Profiles.Add(VaultSandbox.ProfileWith("sample-dev", key));
            vault.Session.Save(vault.Session.Payload);
        }

        await RunInTerminalAsync(
            [PtyStep.TypeFile("Enter passphrase for identity file", Write("passphrase", VaultSandbox.Passphrase))],
            "-d", "-i", PathOf("data", "identity.age"), "-o", PathOf("payload"), PathOf("data", "vault.age"));

        Assert.Equal(key.Value, KeyIn(File.ReadAllText(PathOf("payload"))));
    }

    [Fact]
    public async Task A_vault_whose_files_age_wrote_opens()
    {
        SkipWithoutTerminal();
        var key = SentinelKey.Create();
        using var identity = AgeIdentity.Generate();
        using var payload = new VaultPayload();
        payload.Profiles.Add(VaultSandbox.ProfileWith("sample-dev", key));
        using var content = new SecretBufferWriter();
        VaultPayloadWriter.Write(payload, generation: 1, content);
        var files = new VaultFiles(PathOf("data"), PathOf("state"));
        Directory.CreateDirectory(PathOf("data"));
        var passphraseFile = Write("passphrase", VaultSandbox.Passphrase);

        await RunAsync(
            "age", "-r", AgeIdentityTests.RecipientTextOf(identity), "-o", files.VaultFile, Write("payload", content.Written));
        await RunInTerminalAsync(
            [PtyStep.TypeFile("secure one): ", passphraseFile), PtyStep.TypeFile("Confirm passphrase: ", passphraseFile)],
            "-p", "-o", files.IdentityFile, Write("identity.txt", [.. identity.ToText(), (byte)'\n']));

        using var session = new VaultStore(files, VaultStore.WorkFactor).Open(VaultSandbox.Passphrase);
        Assert.True(((StoredKey)session.Payload.Profiles[0].Bindings[0].Key!).Matches(key.Bytes));
    }

    private static void SkipWithoutTerminal() =>
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");

    private static string? KeyIn(string payload)
    {
        using var json = JsonDocument.Parse(payload);
        return json.RootElement.GetProperty("profiles")[0].GetProperty("bindings")[0].GetProperty("key").GetProperty("value").GetString();
    }

    private static async Task<ProcessResult> RunAsync(string program, params string[] arguments)
    {
        var result = await ProcessRunner.RunAsync(program, arguments);
        Assert.True(result.ExitCode == 0, result.StandardError);
        return result;
    }

    private static async Task RunInTerminalAsync(PtyStep[] steps, params string[] arguments)
    {
        var result = await PtyHarness.RunAsync(new PtyCommand("age", arguments) { Steps = steps });
        Assert.True(result.ExitCode == 0, result.Screen);
    }

    private static bool IsOnPath(string program) =>
        (Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator)
            .Any(folder => File.Exists(Path.Combine(folder, program)) || File.Exists(Path.Combine(folder, program + ".exe")));

    private string PathOf(params string[] parts) => _directory.PathOf(parts);

    private string Write(string name, ReadOnlySpan<byte> content)
    {
        File.WriteAllBytes(PathOf(name), content);
        return PathOf(name);
    }
}
