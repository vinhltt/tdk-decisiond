using System.Text;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Contracts.Upstream;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Pty;
using Tdkd.TestSupport.Sockets;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>
/// A person at a terminal who answers the expected prompts in order. It also sees whether a prompt hides what is typed.
/// </summary>
internal sealed class UserAtTerminal : IUserTerminal
{
    private readonly Queue<Reply> _replies = new();
    private readonly StringBuilder _screen = new();

    private sealed record Reply(string Prompt, bool IsHidden, Func<string?> Type);

    /// <summary>Prompts and lines, without the secrets that were shown on purpose.</summary>
    public string Screen => _screen.ToString();

    /// <summary>The screen as running text, for sentences that were broken into lines.</summary>
    public string Prose => Screen.ReplaceLineEndings(" ");

    /// <summary>Secrets that the command showed to the terminal, in order.</summary>
    public List<string> ShownSecrets { get; } = [];

    /// <summary>Set when a command asked something else than expected. A command may turn the exception into an exit code.</summary>
    public Exception? Surprise { get; private set; }

    public int RepliesLeft => _replies.Count;

    public UserAtTerminal Types(string prompt, SentinelKey secret) => Types(prompt, () => secret.Value);

    /// <param name="type">Called when the prompt appears, so it can use what was shown before.</param>
    public UserAtTerminal Types(string prompt, Func<string> type) => Expect(new Reply(prompt, true, type));

    public UserAtTerminal Answers(string prompt, string text) => Expect(new Reply(prompt, false, () => text));

    /// <summary>Ends the input at a prompt, as Ctrl-D does.</summary>
    public UserAtTerminal LeavesAt(string prompt, bool isHidden = false) => Expect(new Reply(prompt, isHidden, () => null));

    public byte[] ReadSecret(string prompt) => Encoding.UTF8.GetBytes(Next(prompt, isHidden: true));

    public string ReadLine(string prompt) => Next(prompt, isHidden: false);

    public void WriteLine(string text) => _screen.AppendLine(text);

    public void WriteSecretLine(ReadOnlySpan<byte> secret) => ShownSecrets.Add(Encoding.UTF8.GetString(secret));

    public void Dispose()
    {
    }

    private UserAtTerminal Expect(Reply reply)
    {
        _replies.Enqueue(reply);
        return this;
    }

    private string Next(string prompt, bool isHidden)
    {
        _screen.AppendLine(prompt);
        if (!_replies.TryDequeue(out var reply) || reply.IsHidden != isHidden
            || !prompt.Contains(reply.Prompt, StringComparison.Ordinal))
        {
            Surprise = new InvalidOperationException(
                $"Expected {(reply is null ? "no prompt" : $"'{reply.Prompt}'")}, but the command asked '{prompt}'");
            throw Surprise;
        }

        return reply.Type() ?? throw new OperationCanceledException();
    }
}

internal sealed record CommandResult(int ExitCode, string Output, string Error, UserAtTerminal User)
{
    public string Everything => Output + Error + User.Screen;
}

/// <summary>One user's files in a temporary directory, with a real vault in it.</summary>
internal sealed class CommandWorld : IDisposable
{
    public const string Profile = "sample-dev";
    public const string PassphrasePrompt = PassphraseIdentitySource.Prompt;
    public const string Yes = "y";

    private readonly TemporaryDirectory _directory = new();
    private readonly List<SentinelKey> _secrets = [];
    private byte[]? _recoveryKey;

    public CommandWorld()
    {
        Variables = new Dictionary<string, string?>
        {
            ["HOME"] = _directory.PathOf("home"),
            ["LOCALAPPDATA"] = _directory.PathOf("local"),
            ["XDG_CONFIG_HOME"] = _directory.PathOf("config"),
            ["XDG_DATA_HOME"] = _directory.PathOf("data"),
            ["XDG_STATE_HOME"] = _directory.PathOf("state"),
            ["XDG_RUNTIME_DIR"] = _directory.PathOf("run"),
        };
        User = UserEnvironment.Current with
        {
            Home = _directory.PathOf("home"), Variable = Variables.GetValueOrDefault, SessionDirectory = null,
        };
        Passphrase = NewSecret();
        Service = new FakeServiceManager(_directory.PathOf("service"));
    }

    /// <summary>The broker service of this machine, which is not installed at first.</summary>
    public FakeServiceManager Service { get; }

    /// <summary>Refuses the program of a command that runs as root; accepts every one at first.</summary>
    public Action<string> RequireProtectedProgram { get; set; } = _ => { };

    public IReadOnlyDictionary<string, string?> Variables { get; }

    public UserEnvironment User { get; }

    public TdkdPaths Paths => TdkdPaths.For(User);

    public string VaultFile => Path.Combine(Paths.DataDirectory, "vault.age");

    public string IdentityFile => Path.Combine(Paths.DataDirectory, "identity.age");

    /// <summary>Where the broker of the programs listens. On Windows all worlds have the same one; see <see cref="UsesOwnPipe"/>.</summary>
    public string Address => BrokerAddress.ForUser(User).Location;

    public bool IsAddressTaken => LocalAddress.IsTaken(Address);

    public SentinelKey Passphrase { get; }

    public string RecoveryKey => Encoding.ASCII.GetString(_recoveryKey!);

    public IVaultStore Store => LocalVault.Open(Paths);

    /// <summary>A command that opens the vault asks for the passphrase first.</summary>
    public UserAtTerminal UserWithPassphrase => new UserAtTerminal().Types(PassphrasePrompt, Passphrase);

    /// <summary>Every result is checked for the secrets made here.</summary>
    public SentinelKey NewSecret()
    {
        var secret = SentinelKey.Create();
        _secrets.Add(secret);
        return secret;
    }

    public string PathOf(params string[] parts) => _directory.PathOf(parts);

    public PtyStep TypeSecret(string prompt, SentinelKey secret) => PtyStep.TypeFile(prompt, secret.WriteTo(_directory));

    public PtyStep TypePassphrase() => TypeSecret(PassphrasePrompt, Passphrase);

    public CommandWorld WithVault(Action<VaultPayload>? arrange = null)
    {
        using var created = Store.Create(Passphrase.Bytes, withRecovery: true);
        _recoveryKey = [.. created.RecoveryKey!];
        if (arrange is not null)
        {
            arrange(created.Session.Payload);
            created.Session.Save(created.Session.Payload);
        }

        return this;
    }

    /// <summary>A vault with one profile that holds <paramref name="bindings"/>; the first one is its default.</summary>
    public CommandWorld WithProfile(params VaultBinding[] bindings) => WithVault(payload =>
    {
        var profile = new VaultProfile { Name = Profile, DefaultBinding = bindings.FirstOrDefault()?.Name };
        profile.Bindings.AddRange(bindings);
        payload.Profiles.Add(profile);
    });

    public static VaultBinding Provider(string name, SentinelKey key) =>
        new() { Name = name, Key = StoredKeys.Create(key.Bytes) };

    public static VaultBinding Endpoint(string name, SentinelKey? key, string origin = "https://sample.example") => new()
    {
        Name = name,
        Endpoint = new VaultEndpoint
        {
            Origin = UpstreamOrigin.Parse(origin),
            Format = WireFormat.SystemOne,
            Auth = AuthHeader.Bearer,
        },
        Key = key is null ? null : StoredKeys.Create(key.Bytes),
    };

    /// <summary>Looks into the saved vault. The recovery key opens it without the cost of a passphrase.</summary>
    public T Read<T>(Func<VaultPayload, T> read)
    {
        using var session = Store.OpenWithRecovery(_recoveryKey);
        return read(session.Payload);
    }

    public long Generation => Read(payload => payload.Generation);

    public bool Opens(SentinelKey passphrase) => Opens(passphrase.Value);

    public bool Opens(string passphrase)
    {
        try
        {
            Store.Open(Encoding.UTF8.GetBytes(passphrase)).Dispose();
            return true;
        }
        catch (VaultException exception) when (exception.Error == VaultError.WrongUnlockSecret)
        {
            return false;
        }
    }

    public void WriteConfig(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Paths.ConfigFile)!);
        File.WriteAllText(Paths.ConfigFile, content);
    }

    public string ReadConfig() => File.ReadAllText(Paths.ConfigFile);

    /// <summary>Runs a command inside the test process and checks that it asked exactly what was expected.</summary>
    public async Task<CommandResult> RunAsync(UserAtTerminal user, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var environment = new CommandEnvironment
        {
            User = User,
            OpenTerminal = () => user,
            Service = () => Service,
            Program = "/usr/local/bin/tdkd-broker",
            RequireProtectedProgram = RequireProtectedProgram,
        };
        var exitCode = await Task.Run(() => BrokerCommandLine.Run(args, output, error, () => environment));
        var result = new CommandResult(exitCode, output.ToString(), error.ToString(), user);

        Assert.True(user.Surprise is null, $"{user.Surprise?.Message}\n{result.Everything}");
        Assert.True(user.RepliesLeft == 0, $"{user.RepliesLeft} prompts never appeared\n{result.Everything}");
        RequireNoSecret(result.Everything);
        return result;
    }

    /// <summary>Runs the program in a terminal of its own.</summary>
    /// <param name="redirect">Takes standard input from an empty file and sends the other streams to files.</param>
    /// <returns>Exit code and standard output, or the whole screen when nothing is redirected.</returns>
    public async Task<(int ExitCode, string Output)> RunInTerminalAsync(bool redirect, PtyStep[] steps, params string[] args)
    {
        var (file, arguments) = BrokerProgram.CommandLine(args);
        var result = await PtyHarness.RunAsync(new PtyCommand(file, arguments)
        {
            Steps = steps,
            Environment = Variables,
            RedirectStandardStreams = redirect,
        });
        RequireNoSecret(result.Screen + result.StandardOutput + result.StandardError);
        return (result.ExitCode, redirect ? result.StandardOutput + result.StandardError : result.Screen);
    }

    public async Task<ProcessResult> RunWithoutTerminalAsync(params string[] args)
    {
        var (file, arguments) = BrokerProgram.CommandLine(args);
        return await NoControllingTerminal.RunAsync(file, arguments, new ProcessOptions { Environment = Variables });
    }

    /// <summary>A recipient counts as a secret as well: whoever knows one can forge a vault.</summary>
    public void RequireNoSecret(string text)
    {
        Assert.DoesNotContain(_secrets, secret => secret.IsIn(text));
        Assert.DoesNotContain("age1", text, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose() => _directory.Dispose();
}

/// <summary>The broker as a program: the published one when TDKD_BIN_DIR names its folder, or the one built with the tests.</summary>
internal static class BrokerProgram
{
    public static (string File, string[] Arguments) CommandLine(params string[] args)
    {
        var folder = Environment.GetEnvironmentVariable("TDKD_BIN_DIR");
        return string.IsNullOrEmpty(folder)
            ? (DotnetHost.FileName, [Path.Combine(AppContext.BaseDirectory, "tdkd-broker.dll"), .. args])
            : (Path.Combine(Path.GetFullPath(folder, RepositoryRoot.PathOf()), "tdkd-broker"), args);
    }
}

/// <summary>
/// On Windows the broker of a user has one name on the whole computer, so tests that unlock with the program itself run one
/// after the other.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UsesOwnPipe
{
    public const string Name = "Uses the pipe of this user";
}
