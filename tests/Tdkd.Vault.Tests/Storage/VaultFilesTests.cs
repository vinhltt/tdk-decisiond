using Tdkd.TestSupport;
using Tdkd.Vault.Payload;
using Tdkd.Vault.Storage;
using static Tdkd.Vault.Tests.VaultSandbox;

namespace Tdkd.Vault.Tests.Storage;

public sealed class VaultFilesTests : IDisposable
{
    private const string WriterDataDirectory = "TDKD_TEST_WRITER_DATA_DIRECTORY";
    private const string WriterStateDirectory = "TDKD_TEST_WRITER_STATE_DIRECTORY";
    private const string WriterName = "TDKD_TEST_WRITER_NAME";
    private const int SavesPerWriter = 25;

    private readonly VaultSandbox _sandbox = new();

    private VaultFiles Files => _sandbox.Files;

    public void Dispose() => _sandbox.Dispose();

    [Fact]
    public void Leftovers_of_an_interrupted_write_are_ignored_and_then_removed()
    {
        _sandbox.CreateVault();
        string[] leftovers = [Files.VaultFile + ".tmp", Files.IdentityFile + ".tmp", Files.GenerationFile + ".tmp"];
        foreach (var leftover in leftovers)
        {
            File.WriteAllText(leftover, "SAMPLE");
        }

        using (var session = _sandbox.Store.Open(Passphrase))
        {
            Assert.False(session.CheckRollback().IsRollback);
            session.ChangePassphrase(OtherPassphrase);
        }

        Assert.All(leftovers, leftover => Assert.False(File.Exists(leftover)));
        _sandbox.Store.Open(OtherPassphrase).Dispose();
    }

    [Fact]
    public void A_failed_write_keeps_the_old_file()
    {
        _sandbox.CreateVault();
        var before = File.ReadAllBytes(Files.VaultFile);

        // A directory in place of the temporary file makes the write fail like a full disk.
        Directory.CreateDirectory(Files.VaultFile + ".tmp");
        using (var session = _sandbox.Store.Open(Passphrase))
        {
            session.Payload.Profiles.Add(new VaultProfile { Name = "sample-work" });
            Assert.ThrowsAny<Exception>(() => session.Save(session.Payload));
            Assert.Equal(before, File.ReadAllBytes(Files.VaultFile));

            Directory.Delete(Files.VaultFile + ".tmp");
            session.Save(session.Payload);
        }

        using var reopened = _sandbox.Store.Open(Passphrase);
        Assert.Equal(["sample-dev", "sample-work"], NamesOf(reopened));
        Assert.Equal(3, reopened.Payload.Generation);
    }

    [Fact]
    public async Task A_second_process_waits_for_the_lock_but_not_forever()
    {
        _sandbox.CreateVault();
        var impatient = new VaultFiles(_sandbox.DataDirectory, _sandbox.StateDirectory, TimeSpan.FromMilliseconds(100));
        Task<IDisposable> patient;
        using (Files.Lock())
        {
            VaultAssert.Fails(VaultError.Conflict, () => impatient.Lock());
            patient = Task.Run(Files.Lock, TestContext.Current.CancellationToken);
            await Task.Delay(100, TestContext.Current.CancellationToken);
            Assert.False(patient.IsCompleted);
        }

        (await patient).Dispose();
        impatient.Lock().Dispose();
    }

    [Fact]
    public async Task A_vault_is_not_missing_while_another_process_replaces_its_file()
    {
        _sandbox.CreateVault();
        var aside = Files.VaultFile + ".aside";
        Task<bool> exists;
        Task<string[]> names;
        using (Files.Lock())
        {
            // What replacing a file looks like from outside on Windows, only longer.
            File.Move(Files.VaultFile, aside);
            exists = Task.Run(() => _sandbox.Store.Exists, TestContext.Current.CancellationToken);
            names = Task.Run(
                () =>
                {
                    using var session = _sandbox.Store.Open(Passphrase);
                    return NamesOf(session).ToArray();
                },
                TestContext.Current.CancellationToken);
            await Task.Delay(100, TestContext.Current.CancellationToken);
            File.Move(aside, Files.VaultFile);
        }

        Assert.True(await exists);
        Assert.Equal(["sample-dev"], await names);
    }

    [Fact]
    public async Task Processes_that_save_at_the_same_time_lose_nothing()
    {
        string[] writers = ["sample-a", "sample-b", "sample-c"];
        _sandbox.CreateVault();

        var results = await Task.WhenAll(writers.Select(writer => ProcessRunner.RunAsync(
            DotnetHost.FileName,
            [typeof(VaultFilesTests).Assembly.Location, "-explicit", "only", "-method", $"{typeof(VaultFilesTests)}.{nameof(Save_many_times)}"],
            new ProcessOptions
            {
                Environment = new Dictionary<string, string?>
                {
                    [WriterDataDirectory] = _sandbox.DataDirectory,
                    [WriterStateDirectory] = _sandbox.StateDirectory,
                    [WriterName] = writer,
                },
            })));

        Assert.All(results, result => Assert.True(result.ExitCode == 0, result.StandardOutput));
        using var session = _sandbox.Store.Open(Passphrase);
        var expected = writers.SelectMany(writer => Enumerable.Range(0, SavesPerWriter).Select(i => $"{writer}-{i}"));
        Assert.Equal(expected.Append("sample-dev").Order(), NamesOf(session).Order());

        // Every save was based on the one before, so none was counted twice and none was overwritten.
        Assert.Equal(2 + writers.Length * SavesPerWriter, session.Payload.Generation);
        Assert.False(session.CheckRollback().IsRollback);
    }

    /// <summary>Not a test of its own: the test above runs it in several processes.</summary>
    [Fact(Explicit = true)]
    public void Save_many_times()
    {
        var files = new VaultFiles(
            Environment.GetEnvironmentVariable(WriterDataDirectory)!, Environment.GetEnvironmentVariable(WriterStateDirectory)!);
        var store = new VaultStore(files, LowWorkFactor);
        for (var i = 0; i < SavesPerWriter; i++)
        {
            while (!TryAddProfile(store, $"{Environment.GetEnvironmentVariable(WriterName)}-{i}"))
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private static bool TryAddProfile(VaultStore store, string name)
    {
        try
        {
            using var session = store.Open(Passphrase);
            session.Payload.Profiles.Add(new VaultProfile { Name = name });
            session.Save(session.Payload);
            return true;
        }
        catch (VaultException exception) when (exception.Error == VaultError.Conflict)
        {
            return false;
        }
    }
}
