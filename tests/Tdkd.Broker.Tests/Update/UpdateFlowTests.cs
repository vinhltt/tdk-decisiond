using System.CommandLine;
using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Platform;
using Tdkd.Broker.Terminal;
using Tdkd.Broker.Tests.Commands;
using Tdkd.Broker.Tests.Daemon;
using Tdkd.Broker.Update;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Release;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.Broker.Tests.Update;

/// <summary>Updates real files in temporary folders from releases that the real verifier checks.</summary>
[Collection(ReplacesPrograms.Name)]
[UnsupportedOSPlatform("windows")]
public sealed class UpdateFlowTests : IDisposable
{
    private const UnixFileMode Executable =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
        | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    private const UnixFileMode ReadOnlyFolder =
        UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute;

    private readonly TemporaryDirectory _directory = new();
    private readonly SampleKey _key = new();
    private readonly MemorySource _source = new() { Latest = "1.1.0" };
    private readonly ScriptedTerminal _terminal = new();
    private FakeServiceManager? _service;

    public UpdateFlowTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The sample programs are shell scripts");
        Own = CreateFolder("bin");
        Service = _directory.PathOf("service");
        Install(Own, "1.0.0");
        _source.Releases["1.1.0"] = SampleRelease.Create(_key, "1.1.0");
    }

    private string Own { get; }

    private string Service { get; }

    public void Dispose()
    {
        _key.Dispose();
        _directory.Dispose();
    }

    [Fact]
    public async Task The_newest_release_replaces_both_programs_and_leaves_nothing_else()
    {
        Assert.Equal(ExitCodes.Success, await RunAsync());

        AssertInstalled(Own, "1.1.0");
        Assert.All(["tdkd", "tdkd-broker"], name => Assert.Equal(Executable, File.GetUnixFileMode(Path.Combine(Own, name))));
        Assert.Contains($"Installed version 1.1.0 in {Own}.", _terminal.Screen);
        Assert.Equal(
            "No broker of yours answers, so none was stopped. Run 'tdkd-broker unlock' when you need it.", _terminal.Shown[^1]);
    }

    /// <summary>It goes on with the old program and its keys. Only Linux tells it apart from a broker that has ended.</summary>
    [Fact]
    public async Task A_broker_that_hangs_is_not_taken_for_one_that_has_ended()
    {
        await using var world = new BrokerWorld();
        Directory.CreateDirectory(Path.GetDirectoryName(world.Address)!);
        using var hanging = BrokerSocket.Bind(world.Address);
        hanging.Listen(0);
        using var waiting = await WaitingCallers.FillQueueAsync(world.Address, TestContext.Current.CancellationToken);

        var exitCode = await RunAsync(
            adjust: environment => environment with { User = world.User, StopTimeout = TimeSpan.FromMilliseconds(500) });

        var (expected, message) = OperatingSystem.IsMacOS()
            ? (ExitCodes.Success, "a broker of yours that hangs can look the same, and it still holds its keys. To end it")
            : (ExitCodes.InternalError, "what listens on the broker socket did not stop");
        Assert.Equal(expected, exitCode);
        Assert.Contains(message, _terminal.Shown[^1]);
        AssertInstalled(Own, "1.1.0");
    }

    [Fact]
    public async Task The_running_broker_is_stopped_and_the_user_is_asked_to_unlock_again()
    {
        await using var world = new BrokerWorld();
        var vault = world.Vault(world.ProfileFor("http://127.0.0.1:9"));
        var broker = await world.UnlockAsync(vault);

        Assert.Equal(ExitCodes.Success, await RunAsync(adjust: environment => environment with { User = world.User }));

        Assert.Equal(ExitCodes.Success, await broker.Run);
        Assert.Contains("its keys are wiped. Run 'tdkd-broker unlock'", _terminal.Shown[^1]);
        Assert.Equal(1, vault.TimesOpened);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_broker_that_is_gone_without_an_answer_is_not_said_to_have_wiped_its_keys(bool leavesSocket)
    {
        await using var world = new BrokerWorld();
        using var broker = world.OccupyUntilLock(leavesSocket);

        Assert.Equal(ExitCodes.Success, await RunAsync(adjust: environment => environment with { User = world.User }));

        Assert.Contains("it did not confirm that its keys are wiped. Run 'tdkd-broker unlock'", _terminal.Shown[^1]);
        Assert.Equal(
            leavesSocket && OperatingSystem.IsMacOS(),
            _terminal.Shown[^1].Contains("a broker of yours that hangs can look the same", StringComparison.Ordinal));
    }

    /// <summary>
    /// Root cannot reach it, or finds at its address a program that it does not trust. Only its user can unlock the next one.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Root_leaves_the_broker_of_the_user_alone_and_says_how_to_start_the_new_one(bool isAtAddress)
    {
        await using var world = new BrokerWorld();
        using var other = isAtAddress ? world.Occupy(_ => "sample") : null;

        var exitCode = await RunAsync(adjust: environment => environment with { User = world.User, IsRoot = true });

        Assert.Equal(ExitCodes.Success, exitCode);
        AssertInstalled(Own, "1.1.0");
        Assert.Contains("If you unlocked a broker under your own account", _terminal.Shown[^1]);
        Assert.Contains("run 'tdkd-broker lock' and then 'tdkd-broker unlock', without sudo", _terminal.Shown[^1]);
        Assert.Equal(isAtAddress, world.IsAddressTaken);
    }

    [Fact]
    public async Task Root_stops_a_broker_of_its_own()
    {
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor("http://127.0.0.1:9")));

        Assert.Equal(
            ExitCodes.Success,
            await RunAsync(adjust: environment => environment with { User = world.User, IsRoot = true }));

        Assert.Equal(ExitCodes.Success, await broker.Run);
        Assert.Contains("its keys are wiped. Run 'tdkd-broker unlock'", _terminal.Shown[^1]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task An_administrator_gets_the_service_restarted_with_the_new_version(bool isRunning, bool hasFailed)
    {
        _service = ServiceIn(new ServiceState { IsInstalled = true, IsRunning = isRunning, HasFailed = hasFailed });

        Assert.Equal(ExitCodes.Success, await RunAsync());

        Assert.Equal(["restart"], _service.Actions);
        Assert.Contains("restarted and runs the new version", _terminal.Screen);
    }

    [Fact]
    public async Task Anybody_else_is_told_how_to_restart_the_service()
    {
        _service = ServiceIn(new ServiceState { IsInstalled = true, IsRunning = true });
        _service.IsAdministrator = false;

        Assert.Equal(ExitCodes.Success, await RunAsync());

        Assert.Empty(_service.Actions);
        Assert.Contains("still runs the old version", _terminal.Screen);
        Assert.Contains(_service.RestartCommand, _terminal.Screen);
    }

    [Fact]
    public async Task A_service_that_was_stopped_on_purpose_stays_stopped()
    {
        _service = ServiceIn(new ServiceState { IsInstalled = true });

        Assert.Equal(ExitCodes.Success, await RunAsync());

        Assert.Empty(_service.Actions);
        Assert.DoesNotContain("service", _terminal.Screen);
    }

    [Fact]
    public async Task A_service_that_does_not_start_with_the_new_version_is_an_error_after_the_update()
    {
        _service = ServiceIn(new ServiceState { IsInstalled = true, IsRunning = true });
        _service.Failure = new CommandException("sample failure");

        Assert.Equal(ExitCodes.InternalError, await RunAsync());

        AssertInstalled(Own, "1.1.0");
        Assert.Contains("The programs are updated. sample failure", _terminal.Screen);
    }

    /// <summary>The programs are replaced by then, so whatever is wrong with the service must not stop the rest.</summary>
    [Theory]
    [InlineData(false, ExitCodes.Success)]
    [InlineData(true, ExitCodes.InternalError)]
    public async Task An_update_goes_on_when_nobody_can_tell_whether_the_service_runs(bool isAdministrator, int expected)
    {
        Exception[] failures = [new IOException("sample failure"), new UnauthorizedAccessException("sample failure"), new CommandException("sample failure")];
        foreach (var failure in failures)
        {
            _service = ServiceIn(new ServiceState { IsInstalled = true, IsRunning = true });
            _service.IsAdministrator = isAdministrator;
            _service.StateFailure = failure;

            Assert.Equal(expected, await RunAsync(new UpdateOptions(null, Force: true)));

            AssertInstalled(Own, "1.1.0");
            Assert.Empty(_service.Actions);
            Assert.Contains("sample failure", _terminal.Screen);
            Assert.Contains(_service.RestartCommand, _terminal.Screen);
            Assert.Contains("No broker of yours answers", _terminal.Screen);
        }
    }

    [Fact]
    public async Task A_refused_update_leaves_the_running_broker_alone()
    {
        await using var world = new BrokerWorld();
        var broker = await world.UnlockAsync(world.Vault(world.ProfileFor("http://127.0.0.1:9")));
        _source.Releases["1.1.0"].Files[SampleRelease.BrokerAsset][0] ^= 1;

        await AssertNotVerifiedAsync(environment => environment with { User = world.User });

        Assert.False(broker.Run.IsCompleted);
        Assert.Equal(BrokerWorld.Profile, Assert.Single((await broker.StatusAsync()).Profiles).Name);
    }

    [Fact]
    public async Task A_release_signed_with_another_key_is_refused()
    {
        using var other = new SampleKey();
        _source.Releases["1.1.0"].Sign(other);

        await AssertNotVerifiedAsync();
        Assert.DoesNotContain(_source.Asked, asked => asked.Contains("tdkd", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(ReleaseAssets.Checksums)]
    [InlineData(ReleaseAssets.Signature)]
    [InlineData("client")]
    [InlineData("broker")]
    public async Task A_file_with_one_changed_byte_is_refused(string file)
    {
        var asset = file switch { "client" => SampleRelease.ClientAsset, "broker" => SampleRelease.BrokerAsset, _ => file };
        _source.Releases["1.1.0"].Files[asset][^2] ^= 1;

        await AssertNotVerifiedAsync();
    }

    [Fact]
    public async Task An_old_release_served_under_a_new_number_is_refused()
    {
        _source.Releases["1.1.0"] = SampleRelease.Create(_key, "0.9.0");

        await AssertNotVerifiedAsync();
    }

    [Fact]
    public async Task Programs_that_do_not_run_here_are_not_installed()
    {
        var release = _source.Releases["1.1.0"];
        release.Files[SampleRelease.BrokerAsset] = "#!/bin/sh\nexit 3\n"u8.ToArray();
        release.Sign(_key);

        var refusal = await AssertRefusedAsync(ExitCodes.InternalError);
        Assert.Contains("does not run on this machine", refusal.Message);
    }

    [Fact]
    public async Task An_installed_version_is_installed_again_only_by_force()
    {
        _source.Releases["1.0.0"] = SampleRelease.Create(_key, "1.0.0");
        _source.Latest = "1.0.0";
        var marked = Path.Combine(Own, "tdkd");
        File.AppendAllText(marked, "# not from the release\n");

        Assert.Equal(ExitCodes.Success, await RunAsync());
        Assert.Equal(ExitCodes.Success, await RunAsync(new UpdateOptions("1.0.0", Force: false)));
        Assert.Contains("not from the release", File.ReadAllText(marked));
        Assert.Contains("already installed. Use --force", _terminal.Shown[^1]);
        Assert.DoesNotContain(_source.Asked, asked => asked.Contains(ReleaseAssets.Checksums, StringComparison.Ordinal));

        Assert.Equal(ExitCodes.Success, await RunAsync(new UpdateOptions("1.0.0", Force: true)));
        Assert.DoesNotContain("not from the release", File.ReadAllText(marked));
        AssertInstalled(Own, "1.0.0");
    }

    [Fact]
    public async Task Only_a_named_version_can_be_older_than_the_installed_one()
    {
        _source.Latest = "0.9.0";
        _source.Releases["0.9.0"] = SampleRelease.Create(_key, "0.9.0");

        Assert.Equal(ExitCodes.Success, await RunAsync(new UpdateOptions(null, Force: true)));
        AssertInstalled(Own, "1.0.0");
        Assert.Equal(["latest"], _source.Asked);

        Assert.Equal(ExitCodes.Success, await RunAsync(new UpdateOptions("0.9.0", Force: false)));
        AssertInstalled(Own, "0.9.0");
    }

    [Fact]
    public async Task A_missing_client_next_to_the_broker_is_installed()
    {
        File.Delete(Path.Combine(Own, "tdkd"));

        Assert.Equal(ExitCodes.Success, await RunAsync());
        AssertInstalled(Own, "1.1.0");
    }

    [Theory]
    [InlineData("v1.1.0")]
    [InlineData("1.1")]
    [InlineData("latest")]
    [InlineData("1.1.0/../1.0.0")]
    [InlineData("")]
    public async Task Other_spellings_of_a_version_are_wrong_usage(string version)
    {
        await AssertRefusedAsync(ExitCodes.InvalidUsage, new UpdateOptions(version, false));
        Assert.Empty(_source.Asked);
    }

    [Fact]
    public async Task Without_a_terminal_nothing_is_even_asked()
    {
        await Assert.ThrowsAsync<NoTerminalException>(() => RunAsync(adjust: environment => environment with
        {
            OpenTerminal = () => throw new NoTerminalException(),
        }));

        Assert.Empty(_source.Asked);
        AssertInstalled(Own, "1.0.0");
    }

    [Theory]
    [InlineData("")]
    [InlineData("tdkd")]
    [InlineData("tdkd-broker")]
    public async Task Programs_that_another_user_can_change_are_not_updated(string name)
    {
        var path = Path.Combine(Own, name);
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.OtherWrite);

        var refusal = await AssertRefusedAsync(ExitCodes.UnsafeEnvironment);
        Assert.Contains("chmod go-w", refusal.Message);
        // The install script tells by them which program not to start.
        Assert.Contains("Leave the owner and the rights of what is in it as they are", refusal.Message);
        Assert.DoesNotContain(_source.Asked, asked => asked != "latest");
    }

    [Fact]
    public async Task Without_write_permission_nothing_is_downloaded_and_sudo_is_named()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Root may write everywhere");
        File.SetUnixFileMode(Own, ReadOnlyFolder);

        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync());

        File.SetUnixFileMode(Own, Executable);
        Assert.Equal(ExitCodes.InvalidUsage, refusal.ExitCode);
        Assert.Contains($"'sudo {Own}/tdkd-broker update --version 1.1.0'", refusal.Message);
        Assert.DoesNotContain(_source.Asked, asked => asked != "latest");
        AssertInstalled(Own, "1.0.0");
    }

    [Fact]
    public async Task The_copy_the_service_runs_is_updated_too()
    {
        Directory.CreateDirectory(Service);
        File.SetUnixFileMode(Service, Executable);
        Write(Path.Combine(Service, "tdkd-broker"), SampleRelease.Program("tdkd-broker", "1.0.0"));

        Assert.Equal(ExitCodes.Success, await RunAsync());

        AssertInstalled(Own, "1.1.0");
        Assert.Equal(["tdkd-broker"], FilesIn(Service));
        Assert.Equal(SampleRelease.Program("tdkd-broker", "1.1.0"), File.ReadAllBytes(Path.Combine(Service, "tdkd-broker")));
    }

    /// <summary>Some systems have /usr/local somewhere else, and a program only learns its path without links.</summary>
    [Fact]
    public async Task A_folder_of_the_service_that_is_a_link_to_the_own_folder_is_updated_once()
    {
        Directory.CreateSymbolicLink(Service, Own);
        _service = ServiceIn(new ServiceState { IsInstalled = true, IsRunning = true });

        Assert.Equal(ExitCodes.Success, await RunAsync());

        AssertInstalled(Own, "1.1.0");
        Assert.Contains($"Installed version 1.1.0 in {Own}.", _terminal.Screen);
        Assert.Equal(["restart"], _service.Actions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_of_the_service_that_is_newer_stays_and_is_named(bool isReadOnly)
    {
        Directory.CreateDirectory(Service);
        Install(Service, "2.0.0");
        File.SetUnixFileMode(Service, isReadOnly ? ReadOnlyFolder : Executable);
        _service = ServiceIn(new ServiceState { IsInstalled = true, IsRunning = true });

        var exitCode = await RunAsync();

        File.SetUnixFileMode(Service, Executable);
        Assert.Equal(ExitCodes.Success, exitCode);
        AssertInstalled(Own, "1.1.0");
        AssertInstalled(Service, "2.0.0");
        Assert.Contains($"{Service} keeps version 2.0.0, because the newest release is 1.1.0", _terminal.Screen);
        Assert.Contains($"Installed version 1.1.0 in {Own}.", _terminal.Screen);

        // Its program is the same as before, so there is nothing to restart it for.
        Assert.Empty(_service.Actions);
        Assert.DoesNotContain("broker service", _terminal.Screen);
        Assert.DoesNotContain("sudo", _terminal.Screen);
    }

    [Fact]
    public async Task A_copy_of_the_service_goes_back_to_a_version_that_is_named()
    {
        Directory.CreateDirectory(Service);
        File.SetUnixFileMode(Service, Executable);
        Install(Service, "2.0.0");

        Assert.Equal(ExitCodes.Success, await RunAsync(new UpdateOptions("1.1.0", Force: false)));

        AssertInstalled(Own, "1.1.0");
        AssertInstalled(Service, "1.1.0");
    }

    /// <summary>For example after a version that was named was installed only halfway.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task One_newer_program_keeps_its_folder_as_it_is(bool force)
    {
        Write(Path.Combine(Own, "tdkd"), SampleRelease.Program("tdkd", "2.0.0"));

        Assert.Equal(ExitCodes.Success, await RunAsync(new UpdateOptions(null, force)));

        Assert.Equal(SampleRelease.Program("tdkd", "2.0.0"), File.ReadAllBytes(Path.Combine(Own, "tdkd")));
        Assert.Equal(SampleRelease.Program("tdkd-broker", "1.0.0"), File.ReadAllBytes(Path.Combine(Own, "tdkd-broker")));
        Assert.Contains($"{Own} keeps version 2.0.0", _terminal.Screen);
        Assert.Equal("Nothing was changed.", _terminal.Shown[^1]);
        Assert.Equal(["latest"], _source.Asked);
    }

    /// <summary>Who can change the folder that a link leads to decides what the service starts.</summary>
    [Fact]
    public async Task A_program_of_the_service_behind_a_link_that_others_can_lead_elsewhere_is_refused()
    {
        var open = CreateFolder("open");
        Write(Path.Combine(open, "tdkd-broker"), SampleRelease.Program("tdkd-broker", "1.0.0"));
        File.SetUnixFileMode(open, Executable | UnixFileMode.OtherWrite);
        Directory.CreateDirectory(Service);
        File.SetUnixFileMode(Service, Executable);
        File.CreateSymbolicLink(Path.Combine(Service, "tdkd-broker"), Path.Combine(open, "tdkd-broker"));

        var refusal = await AssertRefusedAsync(ExitCodes.UnsafeEnvironment);

        Assert.Contains(open, refusal.Message);
    }

    [Fact]
    public async Task When_the_copy_of_the_service_cannot_be_changed_nothing_is()
    {
        Assert.SkipWhen(Environment.IsPrivilegedProcess, "Root may write everywhere");
        Directory.CreateDirectory(Service);
        Install(Service, "1.0.0");
        File.SetUnixFileMode(Service, ReadOnlyFolder);

        var refusal = await AssertRefusedAsync(ExitCodes.InvalidUsage);

        File.SetUnixFileMode(Service, Executable);
        Assert.Contains($"'sudo {Service}/tdkd-broker update --version 1.1.0'", refusal.Message);
        AssertInstalled(Service, "1.0.0");
    }

    [Fact]
    public async Task Stopping_the_update_removes_what_was_downloaded()
    {
        using var stop = new CancellationTokenSource();
        _source.OnDownload = asset =>
        {
            if (asset == SampleRelease.BrokerAsset)
            {
                stop.Cancel();
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UpdateFlow.RunAsync(
            new UpdateOptions(null, false), CreateEnvironment(), stop.Token));

        AssertInstalled(Own, "1.0.0");
    }

    [Fact]
    public async Task A_second_update_at_the_same_time_is_refused_and_leftovers_of_a_killed_one_are_removed()
    {
        using (StagingFolder.Create(Own, WriteAccess.RuleFor(isServiceFolder: false)))
        {
            await Assert.ThrowsAsync<CommandException>(() => RunAsync());
        }

        var leftovers = Directory.CreateDirectory(Path.Combine(Own, ".tdkd-update")).FullName;
        File.WriteAllText(Path.Combine(leftovers, "tdkd"), "left behind");

        Assert.Equal(ExitCodes.Success, await RunAsync());
        AssertInstalled(Own, "1.1.0");
    }

    [Fact]
    public async Task A_staging_folder_that_is_a_link_is_refused_and_nothing_behind_it_is_touched()
    {
        var elsewhere = CreateFolder("elsewhere");
        var victim = Path.Combine(elsewhere, "victim");
        File.WriteAllText(victim, "keep");
        Directory.CreateSymbolicLink(Path.Combine(Own, ".tdkd-update"), elsewhere);

        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync());

        AssertStagingRefused(refusal, Path.Combine(Own, ".tdkd-update"));
        Assert.Equal(["victim"], FilesIn(elsewhere));
        Assert.Equal("keep", File.ReadAllText(victim));
    }

    [Fact]
    public async Task A_staging_folder_that_others_can_write_to_is_refused_and_left_alone()
    {
        var staging = Directory.CreateDirectory(Path.Combine(Own, ".tdkd-update")).FullName;
        File.WriteAllText(Path.Combine(staging, "tdkd"), "planted");
        File.SetUnixFileMode(staging, Executable | UnixFileMode.OtherWrite);

        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync());

        AssertStagingRefused(refusal, staging);
        Assert.Equal(["tdkd"], FilesIn(staging));
        Assert.Equal(SampleRelease.Program("tdkd", "1.0.0"), File.ReadAllBytes(Path.Combine(Own, "tdkd")));
    }

    [Fact]
    public async Task A_staging_folder_that_is_a_plain_file_is_refused()
    {
        var staging = Path.Combine(Own, ".tdkd-update");
        File.WriteAllText(staging, "planted");

        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync());

        AssertStagingRefused(refusal, staging);
        Assert.Equal("planted", File.ReadAllText(staging));
    }

    [Fact]
    public async Task A_lock_file_that_is_a_link_is_refused_and_what_it_leads_to_is_not_opened()
    {
        var staging = Directory.CreateDirectory(Path.Combine(Own, ".tdkd-update"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
        var victim = Path.Combine(CreateFolder("elsewhere"), "victim");
        File.WriteAllText(victim, "keep");
        File.CreateSymbolicLink(Path.Combine(staging, "lock"), victim);

        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync());

        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Equal("keep", File.ReadAllText(victim));
    }

    [Fact]
    public async Task A_link_in_place_of_a_backup_is_removed_and_what_it_led_to_is_not_written()
    {
        var victim = Path.Combine(CreateFolder("elsewhere"), "victim");
        File.WriteAllText(victim, "keep");
        File.CreateSymbolicLink(Path.Combine(Own, "tdkd-broker.old"), victim);

        Assert.Equal(ExitCodes.Success, await RunAsync());

        Assert.Equal("keep", File.ReadAllText(victim));
        AssertInstalled(Own, "1.1.0");
    }

    [Fact]
    public async Task A_folder_in_place_of_a_backup_is_refused_and_named_with_the_programs_unchanged()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Own, "tdkd-broker.old")).FullName;

        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync());

        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Contains(folder, refusal.Message);
        Assert.Equal(["tdkd", "tdkd-broker", "tdkd-broker.old"], FilesIn(Own));
        Assert.All(["tdkd", "tdkd-broker"], name =>
            Assert.Equal(SampleRelease.Program(name, "1.0.0"), File.ReadAllBytes(Path.Combine(Own, name))));
    }

    [Fact]
    public async Task A_program_that_is_a_link_into_a_folder_others_can_write_to_is_refused_with_the_way_out()
    {
        var open = CreateFolder("open");
        Write(Path.Combine(open, "tdkd-broker"), SampleRelease.Program("tdkd-broker", "1.0.0"));
        File.SetUnixFileMode(open, Executable | UnixFileMode.OtherWrite);
        File.Delete(Path.Combine(Own, "tdkd-broker"));
        File.CreateSymbolicLink(Path.Combine(Own, "tdkd-broker"), Path.Combine(open, "tdkd-broker"));

        var refusal = await AssertRefusedAsync(ExitCodes.UnsafeEnvironment);

        Assert.Contains(open, refusal.Message);
        Assert.Contains("install again with the install script", refusal.Message);
        Assert.DoesNotContain("--system", refusal.Message);
    }

    [Fact]
    public async Task A_refusal_for_the_folder_of_the_service_asks_for_the_system_install()
    {
        var path = Path.Combine(Own, "tdkd");
        File.SetUnixFileMode(path, File.GetUnixFileMode(path) | UnixFileMode.OtherWrite);

        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync(adjust: environment => environment with
        {
            ServiceFolder = Own,
        }));

        Assert.Contains("install again with the install script (with --system)", refusal.Message);
        Assert.Contains("somebody may have replaced the tdkd-broker that is there", refusal.Message);
    }

    private static void AssertStagingRefused(CommandException refusal, string path)
    {
        Assert.Equal(ExitCodes.UnsafeEnvironment, refusal.ExitCode);
        Assert.Contains(path, refusal.Message);
        Assert.Contains("Find out who made it and move", refusal.Message);
        Assert.Contains("install again with the install script", refusal.Message);
    }

    [Fact]
    public async Task The_command_passes_its_options_on_and_a_refusal_has_an_exit_code()
    {
        var root = new RootCommand { UpdateCommand.Create(CreateEnvironment) };

        var refusal = await Assert.ThrowsAsync<CommandException>(() => root.Parse(["update", "--version", "2.0.0"]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, TestContext.Current.CancellationToken));
        var forced = await root.Parse(["update", "--version", "1.1.0", "--force"])
            .InvokeAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal((ExitCodes.InvalidUsage, "There is no release 2.0.0"), BrokerFailure.Describe(refusal));
        Assert.Equal(ExitCodes.Success, forced);
        AssertInstalled(Own, "1.1.0");
    }

    [Fact]
    public async Task A_program_that_is_not_installed_does_not_update_anything()
    {
        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync(adjust: environment => environment with
        {
            RunningProgram = DotnetHost.FileName,
        }));

        Assert.Equal(ExitCodes.InvalidUsage, refusal.ExitCode);
        Assert.Empty(_source.Asked);
    }

    private Task<int> RunAsync(UpdateOptions? options = null, Func<UpdateEnvironment, UpdateEnvironment>? adjust = null)
    {
        var environment = CreateEnvironment();
        return UpdateFlow.RunAsync(
            options ?? new UpdateOptions(null, false),
            adjust?.Invoke(environment) ?? environment,
            TestContext.Current.CancellationToken);
    }

    private FakeServiceManager ServiceIn(ServiceState state) => new(_directory.PathOf("system")) { State = state };

    private UpdateEnvironment CreateEnvironment() => new()
    {
        User = new UserEnvironment(OsFamily.Linux, _directory.PathOf("home"), "sample", _ => null),
        OpenTerminal = () => _terminal,
        OpenSource = () => _source,
        PublicKeyPem = _key.PublicPem,
        RunningProgram = Path.Combine(Own, "tdkd-broker"),
        RunningVersion = "1.0.0",
        Platform = SampleRelease.Platform,
        ServiceFolder = Service,
        FindService = () => _service,
        IsRoot = false,
    };

    private async Task AssertNotVerifiedAsync(Func<UpdateEnvironment, UpdateEnvironment>? adjust = null)
    {
        await Assert.ThrowsAsync<ReleaseVerificationException>(() => RunAsync(adjust: adjust));
        AssertInstalled(Own, "1.0.0");
    }

    private async Task<CommandException> AssertRefusedAsync(int exitCode, UpdateOptions? options = null)
    {
        var refusal = await Assert.ThrowsAsync<CommandException>(() => RunAsync(options));
        Assert.Equal(exitCode, refusal.ExitCode);
        AssertInstalled(Own, "1.0.0");
        return refusal;
    }

    private static void AssertInstalled(string folder, string version)
    {
        Assert.Equal(["tdkd", "tdkd-broker"], FilesIn(folder));
        Assert.All(["tdkd", "tdkd-broker"], name =>
            Assert.Equal(SampleRelease.Program(name, version), File.ReadAllBytes(Path.Combine(folder, name))));
    }

    private static IEnumerable<string?> FilesIn(string folder) =>
        Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal);

    private static void Install(string folder, string version)
    {
        Write(Path.Combine(folder, "tdkd"), SampleRelease.Program("tdkd", version));
        Write(Path.Combine(folder, "tdkd-broker"), SampleRelease.Program("tdkd-broker", version));
    }

    private static void Write(string path, byte[] content)
    {
        File.WriteAllBytes(path, content);
        File.SetUnixFileMode(path, Executable);
    }

    private string CreateFolder(string name)
    {
        var folder = Directory.CreateDirectory(_directory.PathOf(name)).FullName;
        File.SetUnixFileMode(folder, Executable);
        return folder;
    }
}
