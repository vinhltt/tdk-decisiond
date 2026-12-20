using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Tdkd.Contracts;
using Tdkd.TestSupport.Pty;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Commands;

public sealed class KeyCommandTests : IDisposable
{
    private const string OnlyFromTheVault = "On Windows, keys come only from the vault, which has its own test";
    private const string HttpQuestion = "Use the key over http all the same? [y/N]";
    private const string OnlyLinuxHasHelpers = "Only Linux takes keys from helpers; that the others refuse has its own test";

    private readonly CommandWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact]
    public async Task The_first_key_becomes_the_default_provider_and_only_its_hint_is_shown()
    {
        _world.WithProfile();
        var key = _world.NewSecret();

        var first = await AddAsync("openrouter", _world.UserWithPassphrase.Types("Key for openrouter", key));
        var second = await AddAsync("OpenAI", _world.UserWithPassphrase.Types("Key for openai", _world.NewSecret()));
        var list = await _world.RunAsync(_world.UserWithPassphrase, "key", "list");

        var hint = $"sk-sample-…{key.Value[^4..]}";
        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (first.ExitCode, second.ExitCode));
        Assert.Contains($"Saved the key of openrouter in profile sample-dev: {hint}", first.Output);
        Assert.Contains("openrouter is now the default provider of sample-dev, because it is the first one", first.Output);
        Assert.Contains("tdkd-broker unlock", first.Output);
        Assert.DoesNotContain("default", second.Output);
        Assert.Contains($"sample-dev  openrouter  local-vault  {hint}", list.Output);
        Assert.Contains("sample-dev  openai      local-vault", list.Output);
        _world.Read(payload =>
        {
            var profile = payload.Profiles[0];
            Assert.Equal("openrouter", profile.DefaultBinding);
            Assert.True(((StoredKey)profile.FindBinding("openrouter")!.Key!).Matches(key.Bytes));
            return true;
        });
    }

    [Fact]
    public async Task A_key_that_could_not_be_sent_is_refused_at_the_prompt()
    {
        _world.WithProfile();
        var key = _world.NewSecret();
        var user = _world.UserWithPassphrase
            .Types("Key for openrouter", () => "")
            .Types("Key for openrouter", () => "sample key")
            .Types("Key for openrouter", () => "sk-sämple")
            .Types("Key for openrouter", () => new string('a', 4097))
            .Types("Key for openrouter", key);

        var result = await AddAsync("openrouter", user);

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Equal(4, result.User.Screen.Split("visible ASCII characters without spaces").Length - 1);
        Assert.True(_world.Read(payload => ((StoredKey)payload.Profiles[0].Bindings[0].Key!).Matches(key.Bytes)));
    }

    [Fact]
    public async Task Replacing_a_key_needs_a_yes_and_keeps_the_other_settings()
    {
        var old = CommandWorld.Provider("openrouter", _world.NewSecret());
        old.AllowedModels = ["sample-1"];
        old.Budget = new BudgetLimit(5, null);
        _world.WithProfile(old);
        var key = _world.NewSecret();

        var declined = await AddAsync("openrouter", _world.UserWithPassphrase.Answers("already has a key", "n"));
        var replaced = await AddAsync(
            "openrouter", _world.UserWithPassphrase.Answers("already has a key", "y").Types("Key for openrouter", key));

        Assert.Equal((ExitCodes.InvalidUsage, ExitCodes.Success), (declined.ExitCode, replaced.ExitCode));
        _world.Read(payload =>
        {
            var binding = Assert.Single(payload.Profiles[0].Bindings);
            Assert.True(((StoredKey)binding.Key!).Matches(key.Bytes));
            Assert.Equal(["sample-1"], binding.AllowedModels!);
            Assert.Equal(new BudgetLimit(5, null), binding.Budget);
            return true;
        });
    }

    [Fact]
    public async Task An_endpoint_can_get_a_new_key_without_being_declared_again()
    {
        _world.WithProfile(CommandWorld.Endpoint("sample-gw", key: null));
        var key = _world.NewSecret();

        var result = await AddAsync("sample-gw", _world.UserWithPassphrase.Types("Key for sample-gw", key));

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        _world.Read(payload =>
        {
            var binding = Assert.Single(payload.Profiles[0].Bindings);
            Assert.Equal("https://sample.example", binding.Endpoint!.Origin.ToString());
            Assert.True(((StoredKey)binding.Key!).Matches(key.Bytes));
            return true;
        });
    }

    /// <summary>An endpoint may be declared without a key, so nobody was warned yet when it gets one.</summary>
    [Fact]
    public async Task A_key_for_an_http_endpoint_needs_a_warning_and_a_yes()
    {
        _world.WithProfile(CommandWorld.Endpoint("sample-local", key: null, "http://127.0.0.1:8080"));
        var key = _world.NewSecret();

        var declined = await AddAsync("sample-local", _world.UserWithPassphrase.Answers(HttpQuestion, ""));
        var keptEmpty = _world.Read(payload => payload.Profiles[0].Bindings[0].Key is null);
        var added = await AddAsync(
            "sample-local", _world.UserWithPassphrase.Answers(HttpQuestion, "y").Types("Key for sample-local", key));

        Assert.Equal((ExitCodes.InvalidUsage, true), (declined.ExitCode, keptEmpty));
        Assert.Equal(ExitCodes.Success, added.ExitCode);
        Assert.Contains("the program that answers at http://127.0.0.1:8080 gets the key", added.User.Prose);
        Assert.True(_world.Read(payload => ((StoredKey)payload.Profiles[0].Bindings[0].Key!).Matches(key.Bytes)));
    }

    [Fact]
    public async Task A_key_from_another_source_needs_the_same_yes()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyFromTheVault);
        _world.WithProfile(CommandWorld.Endpoint("sample-local", _world.NewSecret(), "http://127.0.0.1:8080"));

        var declined = await AddAsync(
            "sample-local", _world.UserWithPassphrase.Answers("already has a key", "y").Answers(HttpQuestion, "n"),
            "--source", "env", "--key-env", "SAMPLE_KEY");

        Assert.Equal(ExitCodes.InvalidUsage, declined.ExitCode);
        Assert.True(_world.Read(payload => payload.Profiles[0].Bindings[0].Key is StoredKey));
    }

    [Fact]
    public async Task A_key_for_an_http_endpoint_with_a_name_for_its_address_is_refused()
    {
        _world.WithProfile(CommandWorld.Endpoint("sample-local", key: null, "http://localhost:8080"));

        var result = await AddAsync("sample-local", _world.UserWithPassphrase);

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains("http://127.0.0.1:8080 or http://[::1]:8080", result.Error);
        Assert.True(_world.Read(payload => payload.Profiles[0].Bindings[0].Key is null));
    }

    [Fact]
    public async Task A_name_that_is_no_provider_is_explained_and_not_repeated()
    {
        _world.WithProfile();
        var pasted = _world.NewSecret().Value;

        var result = await AddAsync(pasted, _world.UserWithPassphrase);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("openrouter", result.Error);
        Assert.Contains("tdkd-broker endpoint add", result.Error);
    }

    [Fact]
    public async Task Cloudflare_needs_an_account_id_which_can_be_typed_or_given()
    {
        _world.WithProfile();

        var typed = await AddAsync(
            "cloudflare",
            _world.UserWithPassphrase.Answers("Account id for cloudflare", "sample/../id").Answers("Account id", " 0123abcd ")
                .Types("Key for cloudflare", _world.NewSecret()));
        var afterTyped = AccountId();
        var kept = await AddAsync(
            "cloudflare", _world.UserWithPassphrase.Answers("already has a key", "y").Types("Key for cloudflare", _world.NewSecret()));
        var afterKept = AccountId();
        var given = await AddAsync(
            "cloudflare",
            _world.UserWithPassphrase.Answers("already has a key", "y").Types("Key for cloudflare", _world.NewSecret()),
            "--account-id", "4567cdef");

        Assert.All([typed, kept, given], result => Assert.Equal(ExitCodes.Success, result.ExitCode));
        Assert.Equal(("0123abcd", "0123abcd", "4567cdef"), (afterTyped, afterKept, AccountId()));

        string? AccountId() => _world.Read(payload => payload.Profiles[0].Bindings[0].AccountId);
    }

    [Theory]
    [InlineData("openrouter --account-id 0123abcd", ExitCodes.InvalidUsage, "only for a provider whose address contains one")]
    [InlineData("cloudflare --account-id a/b", ExitCodes.InvalidUsage, "not valid")]
    [InlineData("openrouter --key-env SAMPLE_KEY", ExitCodes.InvalidUsage, "only for --source env")]
    [InlineData("openrouter --source env", ExitCodes.InvalidUsage, "needs --key-env")]
    [InlineData("openrouter --source env --key-env LD_PRELOAD", ExitCodes.UnsafeEnvironment, "refused")]
    [InlineData("openrouter --source env --key-env https_proxy", ExitCodes.UnsafeEnvironment, "refused")]
    [InlineData("openrouter --source env --key-env HOME", ExitCodes.UnsafeEnvironment, "the broker reads that variable itself")]
    [InlineData("openrouter --source env --key-env Sample_Key", ExitCodes.InvalidUsage, "capital letters, digits and underscores")]
    [InlineData("openrouter --source env --key-env 1SAMPLE", ExitCodes.InvalidUsage, "letters, digits and underscores")]
    [InlineData("openrouter --source env --key-env SAMPLE-KEY", ExitCodes.InvalidUsage, "letters, digits and underscores")]
    public async Task What_cannot_work_is_refused_before_the_passphrase(string options, int exitCode, string reason)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyFromTheVault);

        await AssertRefusedBeforeThePassphraseAsync(options, exitCode, reason);
    }

    [Theory]
    [InlineData("openrouter --pass-env HOME", ExitCodes.InvalidUsage, "only for --source exec")]
    [InlineData("openrouter --source env --key-env SAMPLE --pass-env HOME", ExitCodes.InvalidUsage, "only for --source exec")]
    [InlineData("openrouter --source exec", ExitCodes.InvalidUsage, "needs the helper after --")]
    [InlineData("openrouter --source exec --pass-env DOTNET_ROOT -- /bin/sh", ExitCodes.UnsafeEnvironment, "refused")]
    [InlineData("openrouter --source exec -- sh", ExitCodes.InvalidUsage, "absolute path")]
    [InlineData("openrouter --source exec -- /nonexistent/sample", ExitCodes.InvalidUsage, "no program")]
    [InlineData("openrouter --source exec -- /usr", ExitCodes.InvalidUsage, "no program")]
    public async Task A_helper_that_cannot_work_is_refused_before_the_passphrase(string options, int exitCode, string reason)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), OnlyLinuxHasHelpers);

        await AssertRefusedBeforeThePassphraseAsync(options, exitCode, reason);
    }

    private async Task AssertRefusedBeforeThePassphraseAsync(string options, int exitCode, string reason)
    {
        var result = await AddAsync(options.Split(' ')[0], new UserAtTerminal(), options.Split(' ')[1..]);

        Assert.Equal((exitCode, ""), (result.ExitCode, result.Output));
        Assert.Contains(reason, result.Error);
    }

    [Theory]
    [InlineData("--source", "env", "--key-env", "SAMPLE_KEY")]
    [InlineData("--source", "exec", "--pass-env", "SAMPLE_TOKEN", "--", @"C:\sample\helper.exe")]
    [InlineData("--source", "exec")]
    [InlineData("--key-env", "SAMPLE_KEY")]
    public async Task Windows_takes_keys_only_from_the_vault_and_says_why(params string[] source)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

        var result = await AddAsync("openrouter", new UserAtTerminal(), source);

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains("every program of this user can read what a variable or a helper program hands over", result.Error);
        Assert.Contains("paste the key at the prompt", result.Error);
        Assert.False(Directory.Exists(_world.Paths.DataDirectory));
    }

    [Theory]
    [InlineData("--source", "exec", "--pass-env", "SAMPLE_TOKEN", "--", "/bin/sh")]
    [InlineData("--source", "exec")]
    [InlineData("--source", "env", "--key-env", "SAMPLE_KEY", "--pass-env", "SAMPLE_TOKEN")]
    public async Task MacOS_takes_no_key_from_a_helper_and_says_why(params string[] source)
    {
        Assert.SkipUnless(OperatingSystem.IsMacOS(), "macOS only");

        var result = await AddAsync("openrouter", new UserAtTerminal(), source);

        Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
        Assert.Contains("replace the helper between the check and the start", result.Error);
        Assert.Contains("Use --source env, or paste the key at the prompt", result.Error);
        Assert.False(Directory.Exists(_world.Paths.DataDirectory));
    }

    [Fact]
    public async Task Help_shows_only_the_sources_that_this_system_has()
    {
        var result = await _world.RunAsync(new UserAtTerminal(), "key", "add", "--help");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.All(
            ["--source", "--key-env"],
            text => Assert.Equal(!OperatingSystem.IsWindows(), result.Output.Contains(text, StringComparison.Ordinal)));
        Assert.All(
            ["--pass-env", "helper", "exec"],
            text => Assert.Equal(OperatingSystem.IsLinux(), result.Output.Contains(text, StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("--source", "env", "--key-env", "")]
    [InlineData("--source", "exec", "--pass-env", "", "--", "/bin/sh")]
    public async Task An_empty_variable_name_is_explained(params string[] source)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyFromTheVault);
        Assert.SkipWhen(OperatingSystem.IsMacOS() && source.Contains("exec"), OnlyLinuxHasHelpers);

        var result = await AddAsync("openrouter", new UserAtTerminal(), source);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Contains("needs the name of a variable", result.Error);
    }

    /// <summary>The broker knows the key by heart then: the vault keeps it as a name, and other commands would show it.</summary>
    [Theory]
    [InlineData("--source", "env", "--key-env", "<key>")]
    [InlineData("--key-env", "<key>")]
    [InlineData("--source", "exec", "--pass-env", "<key>", "--", "/bin/sh")]
    [InlineData("--pass-env", "<key>")]
    public async Task A_key_that_is_pasted_as_the_name_of_a_variable_is_neither_kept_nor_repeated(params string[] source)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyFromTheVault);
        Assert.SkipWhen(!OperatingSystem.IsLinux() && source.Contains("--pass-env"), OnlyLinuxHasHelpers);
        _world.WithProfile();
        var generation = _world.Generation;

        // A key with a dash is no name at all. One of letters and digits could be the name of a variable.
        foreach (var key in new[] { _world.NewSecret().Value, "sample" + Guid.NewGuid().ToString("N") })
        {
            var result = await AddAsync(
                "openrouter", new UserAtTerminal(), [.. source.Select(part => part == "<key>" ? key : part)]);

            Assert.Equal((ExitCodes.InvalidUsage, ""), (result.ExitCode, result.Output));
            Assert.DoesNotContain(key, result.Everything);
            Assert.Contains("replace it at its provider", result.Error);
        }

        Assert.Equal(generation, _world.Generation);
    }

    /// <summary>Earlier versions took a pasted key for a name, so a vault may have one.</summary>
    [Fact]
    public async Task A_pasted_key_that_is_in_the_vault_already_is_not_shown()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyFromTheVault);
        var key = "sample" + Guid.NewGuid().ToString("N");
        _world.WithProfile(
            new VaultBinding { Name = "openrouter", Key = new EnvironmentKey(key) },
            new VaultBinding { Name = "openai", Key = new EnvironmentKey("SAMPLE_KEY") });
        string[] binding = ["openrouter", "--profile", "sample-dev"];

        var list = await _world.RunAsync(_world.UserWithPassphrase, "key", "list");
        var compare = await _world.RunAsync(_world.UserWithPassphrase, ["key", "compare", .. binding]);
        var replace = await AddAsync("openrouter", _world.UserWithPassphrase.Answers("already has a key", "n"));
        var remove = await _world.RunAsync(_world.UserWithPassphrase.Answers("", "y"), ["key", "rm", .. binding]);
        var clean = await _world.RunAsync(_world.UserWithPassphrase, "key", "list");

        Assert.All([list, compare, replace, remove], result => Assert.DoesNotContain(key, result.Everything));
        Assert.Contains("env, name not shown", list.Output);
        Assert.Contains("env SAMPLE_KEY", list.Output);
        Assert.Contains("replace it at its provider", list.User.Prose);
        Assert.Equal(ExitCodes.Success, remove.ExitCode);
        Assert.DoesNotContain("not shown", clean.Everything);
    }

    [Fact]
    public async Task A_pasted_key_among_the_variables_of_a_helper_is_not_shown_either()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), OnlyLinuxHasHelpers);
        var key = "sample" + Guid.NewGuid().ToString("N");
        _world.WithProfile(new VaultBinding
        {
            Name = "openrouter",
            Key = new HelperKey { FileName = "/bin/sh", Sha256 = new string('0', 64), Arguments = [], PassedVariables = [key] },
        });
        string[] binding = ["openrouter", "--profile", "sample-dev"];

        var list = await _world.RunAsync(_world.UserWithPassphrase, "key", "list");
        var compare = await _world.RunAsync(_world.UserWithPassphrase, ["key", "compare", .. binding]);
        var replace = await AddAsync("openrouter", _world.UserWithPassphrase.Answers("already has a key", "n"));
        var remove = await _world.RunAsync(_world.UserWithPassphrase.Answers("", "y"), ["key", "rm", .. binding]);

        Assert.All([list, compare, replace, remove], result => Assert.DoesNotContain(key, result.Everything));
        Assert.Contains("exec /bin/sh", list.Output);
        Assert.Equal(ExitCodes.Success, remove.ExitCode);
    }

    [Fact]
    public async Task A_key_from_a_variable_stores_only_the_name()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), OnlyFromTheVault);
        _world.WithProfile();

        var result = await AddAsync("openrouter", _world.UserWithPassphrase, "--source", "env", "--key-env", "SAMPLE_KEY");
        var list = await _world.RunAsync(_world.UserWithPassphrase, "key", "list");
        var compare = await _world.RunAsync(_world.UserWithPassphrase, "key", "compare", "openrouter", "--profile", "sample-dev");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("tdkd-broker unlock --key-env SAMPLE_KEY", result.Output);
        Assert.Contains("env SAMPLE_KEY  -", list.Output);
        Assert.Equal(ExitCodes.InvalidUsage, compare.ExitCode);
        Assert.Contains("not in the vault", compare.Error);
        Assert.Equal("SAMPLE_KEY", _world.Read(payload => ((EnvironmentKey)payload.Profiles[0].Bindings[0].Key!).Variable));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_helper_is_stored_as_the_user_saw_and_confirmed_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), OnlyLinuxHasHelpers);
        _world.WithProfile();
        var helper = CreateHelper("helper");
        var link = _world.PathOf("link");
        File.CreateSymbolicLink(link, helper);
        string[] source =
            ["--source", "exec", "--pass-env", "HOME", "--pass-env", "HOME", "--pass-env", "SAMPLE_TOKEN", "--", link, "show", "a \"b\"\u001b[2J"];

        var declined = await AddAsync("openrouter", _world.UserWithPassphrase.Answers("Let the broker run it?", ""), source);
        var afterDeclined = _world.Read(payload => payload.Profiles[0].Bindings.Count);
        var added = await AddAsync("openrouter", _world.UserWithPassphrase.Answers("Let the broker run it?", "y"), source);
        var list = await _world.RunAsync(_world.UserWithPassphrase, "key", "list");

        var digest = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(helper)));
        Assert.Equal((ExitCodes.InvalidUsage, 0), (declined.ExitCode, afterDeclined));
        Assert.Equal(ExitCodes.Success, added.ExitCode);
        Assert.Matches($@"  Program:   {ResolvedPath(helper)}\r?\n", added.User.Screen);
        Assert.Contains($"  SHA-256:   {digest}", added.User.Screen);
        Assert.Contains("  Arguments: \"show\" \"a \\\"b\\\"\\u{1b}[2J\"", added.User.Screen);
        Assert.Contains("  Variables: HOME, SAMPLE_TOKEN", added.User.Screen);
        Assert.Matches(@"Next, set SAMPLE_TOKEN and run:\r?\n  tdkd-broker unlock --key-env SAMPLE_TOKEN\r?\n", added.Output);
        Assert.Matches($"exec {ResolvedPath(helper)} ", list.Output);
        _world.Read(payload =>
        {
            var key = Assert.IsType<HelperKey>(payload.Profiles[0].Bindings[0].Key);
            Assert.Matches($"^{ResolvedPath(helper)}$", key.FileName);
            Assert.Equal(digest, key.Sha256);
            Assert.Equal(["show", "a \"b\"\u001b[2J"], key.Arguments);
            Assert.Equal(["HOME", "SAMPLE_TOKEN"], key.PassedVariables);
            return true;
        });
    }

    [Theory]
    [InlineData(UnixFileMode.GroupWrite, UnixFileMode.None)]
    [InlineData(UnixFileMode.OtherWrite, UnixFileMode.None)]
    [InlineData(UnixFileMode.None, UnixFileMode.GroupWrite)]
    [InlineData(UnixFileMode.None, UnixFileMode.OtherWrite)]
    [InlineData(UnixFileMode.None, UnixFileMode.OtherWrite | UnixFileMode.StickyBit)]
    [UnsupportedOSPlatform("windows")]
    public async Task A_helper_that_other_users_can_replace_is_refused(UnixFileMode onFile, UnixFileMode onDirectory)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), OnlyLinuxHasHelpers);
        var helper = CreateHelper("bin", "helper");
        var directory = Path.GetDirectoryName(helper)!;
        File.SetUnixFileMode(helper, File.GetUnixFileMode(helper) | onFile);
        File.SetUnixFileMode(directory, File.GetUnixFileMode(directory) | onDirectory);

        var result = await AddAsync("openrouter", new UserAtTerminal(), "--source", "exec", "--", helper);

        Assert.Equal(ExitCodes.InvalidUsage, result.ExitCode);
        Assert.Matches($"Other users can change {ResolvedPath(onFile == UnixFileMode.None ? directory : helper)},", result.Error);
        Assert.Contains("chmod go-w", result.Error);
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task A_helper_is_refused_when_a_directory_further_up_is_open_or_when_it_cannot_run()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), OnlyLinuxHasHelpers);
        var deep = CreateHelper("open", "private", "helper");
        var open = _world.PathOf("open");
        File.SetUnixFileMode(open, File.GetUnixFileMode(open) | UnixFileMode.OtherWrite);
        var plain = CreateHelper("plain");
        File.SetUnixFileMode(plain, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        var script = CreateHelper("script");
        File.WriteAllText(script, "#!/bin/sh\necho sample\n", Encoding.ASCII);

        var replaceable = await AddAsync("openrouter", new UserAtTerminal(), "--source", "exec", "--", deep);
        var notExecutable = await AddAsync("openrouter", new UserAtTerminal(), "--source", "exec", "--", plain);
        var interpreted = await AddAsync("openrouter", new UserAtTerminal(), "--source", "exec", "--", script);

        Assert.Equal(ExitCodes.InvalidUsage, interpreted.ExitCode);
        Assert.Contains("Name the interpreter as the helper", interpreted.Error);
        Assert.Matches($"Other users can change {ResolvedPath(open)},", replaceable.Error);
        Assert.Contains("is not executable", notExecutable.Error);
    }

    [Fact]
    public async Task Removing_a_key_says_that_it_still_works_and_clears_the_default()
    {
        _world.WithProfile(
            CommandWorld.Provider("openrouter", _world.NewSecret()), CommandWorld.Endpoint("sample-gw", _world.NewSecret()));

        var declined = await RemoveAsync("openrouter", _world.UserWithPassphrase.Answers("Remove the key of openrouter", "n"));
        var provider = await RemoveAsync("openrouter", _world.UserWithPassphrase.Answers("Remove the key of openrouter", "y"));
        var endpoint = await RemoveAsync("sample-gw", _world.UserWithPassphrase.Answers("Remove the key of sample-gw", "y"));
        var again = await RemoveAsync("sample-gw", _world.UserWithPassphrase);

        Assert.Equal(ExitCodes.InvalidUsage, declined.ExitCode);
        Assert.Equal(ExitCodes.Success, provider.ExitCode);
        Assert.Contains("until you revoke it at its provider", provider.User.Prose);
        Assert.Contains("openrouter was the default provider of sample-dev, which has none now", provider.Output);
        Assert.Contains("sample-gw stays declared and is called without a key", endpoint.Output);
        Assert.Contains("has no key", again.Error);
        _world.Read(payload =>
        {
            var binding = Assert.Single(payload.Profiles[0].Bindings);
            Assert.Equal(("sample-gw", null, null), (binding.Name, binding.Key, payload.Profiles[0].DefaultBinding));
            return true;
        });
    }

    [Fact]
    public async Task Comparing_tells_only_whether_the_keys_match()
    {
        var key = _world.NewSecret();
        _world.WithProfile(CommandWorld.Provider("openrouter", key));
        var before = File.ReadAllBytes(_world.VaultFile);

        var same = await CompareAsync(() => key.Value);
        var other = await CompareAsync(() => _world.NewSecret().Value);
        var part = await CompareAsync(() => key.Value[..^1]);
        var nothing = await CompareAsync(() => "");

        Assert.Equal("The keys match.", same.Output.Trim());
        Assert.All([other, part, nothing], result => Assert.Equal("The keys do not match.", result.Output.Trim()));
        Assert.All([same, other, part, nothing], result => Assert.Equal((ExitCodes.Success, ""), (result.ExitCode, result.Error)));
        Assert.Equal(before, File.ReadAllBytes(_world.VaultFile));

        Task<CommandResult> CompareAsync(Func<string> typed) => _world.RunAsync(
            _world.UserWithPassphrase.Types("Key to compare", typed), "key", "compare", "openrouter", "--profile", "sample-dev");
    }

    [Fact]
    public async Task Without_keys_the_list_says_how_to_add_one()
    {
        _world.WithProfile(CommandWorld.Endpoint("sample-gw", key: null));

        var result = await _world.RunAsync(_world.UserWithPassphrase, "key", "list", "--profile", "sample-dev");

        Assert.Equal(ExitCodes.Success, result.ExitCode);
        Assert.Contains("tdkd-broker key add", result.Output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_key_command_works_in_a_terminal(bool redirect)
    {
        Assert.SkipUnless(PtyHarness.IsSupported, "No terminal harness on this system");
        _world.WithProfile();
        var key = _world.NewSecret();

        (string[] Args, PtyStep[] Steps, string Expected)[] commands =
        [
            (["key", "add", "--profile", "sample-dev", "--provider", "openrouter"],
                [_world.TypePassphrase(), _world.TypeSecret("Key for openrouter", key)], "Saved the key of openrouter"),
            (["key", "add", "--profile", "sample-dev", "--provider", "openai", "--source", "env", "--key-env", "SAMPLE_KEY"],
                [_world.TypePassphrase()], "from the variable SAMPLE_KEY"),
            (["key", "add", "--profile", "sample-dev", "--provider", "gemini", "--source", "exec", "--", "/bin/sh", "-c", "sample"],
                [_world.TypePassphrase(), PtyStep.TypeText("[y/N] ", "y\n")], "now gets its key from /"),
            (["key", "list"], [_world.TypePassphrase()], $"sk-sample-…{key.Value[^4..]}"),
            (["key", "compare", "openrouter", "--profile", "sample-dev"],
                [_world.TypePassphrase(), _world.TypeSecret("Key to compare", key)], "The keys match."),
            (["key", "rm", "openrouter", "--profile", "sample-dev"],
                [_world.TypePassphrase(), PtyStep.TypeText("[y/N] ", "y\n")], "Removed the key of openrouter"),
        ];

        // Keys come only from the vault on Windows, and only Linux has helpers.
        foreach (var (args, steps, expected) in commands.Where(command => OperatingSystem.IsLinux()
            || !command.Args.Contains(OperatingSystem.IsMacOS() ? "exec" : "--source")))
        {
            var (exitCode, output) = await _world.RunInTerminalAsync(redirect, steps, args);

            Assert.True(exitCode == ExitCodes.Success, $"{string.Join(' ', args)} ended with {exitCode}:\n{output}");

            // What Windows writes to a file uses the code page of the console, which may lack the character in the middle.
            Assert.Contains(redirect && OperatingSystem.IsWindows() ? expected.Split('…')[^1] : expected, output);
        }
    }

    private Task<CommandResult> AddAsync(string provider, UserAtTerminal user, params string[] more) =>
        _world.RunAsync(user, ["key", "add", "--profile", CommandWorld.Profile, "--provider", provider, .. more]);

    private Task<CommandResult> RemoveAsync(string name, UserAtTerminal user) =>
        _world.RunAsync(user, "key", "rm", name, "--profile", CommandWorld.Profile);

    /// <summary>The temporary directory of macOS is behind a link, so a resolved path has something in front there.</summary>
    private static string ResolvedPath(string path) => $"(/private)?{Regex.Escape(path)}";

    [UnsupportedOSPlatform("windows")]
    private string CreateHelper(params string[] path)
    {
        const UnixFileMode onlyOwner = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        var file = _world.PathOf(path);
        for (var depth = 1; depth < path.Length; depth++)
        {
            Directory.CreateDirectory(_world.PathOf(path[..depth]), onlyOwner);
        }

        // Never run: adding a helper only inspects it.
        File.WriteAllText(file, "sample program", Encoding.ASCII);
        File.SetUnixFileMode(file, onlyOwner);
        return file;
    }
}
