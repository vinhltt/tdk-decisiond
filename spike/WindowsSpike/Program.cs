using WindowsSpike;

var arguments = new Arguments(args);
var report = new Report(arguments.Get("out"));
UseOwnTemporaryFolder();
try
{
    return arguments.Command switch
    {
        "check" => Vaulting.Check(arguments, report),
        "whoami" => WhoAmI(),
        "check-start" => 0,
        "console" => Console1(),
        "console-matrix" => Terminal.Matrix(arguments, report),
        "prompt" => Terminal.Prompt(arguments, report),
        "pty" => Pty.Host(arguments, report),
        "hold" => Memory.Hold(arguments, report),
        "probe" => Memory.Probe(arguments, report),
        "same-user-suite" => SameUserSuite.Run(arguments, report),
        "unlock" => Unlocking.Launch(arguments, report),
        "unlock-child" => await Unlocking.LaunchedAsync(arguments, report),
        "launch-variant" => Unlocking.TryVariant(arguments, report),
        "mitigated" => Unlocking.RunMitigated(arguments, report),
        "hand-over" => Unlocking.HandOver(arguments, report),
        "receive-key" => Unlocking.ReceiveKey(arguments, report),
        "pipe-registration" => await Pipes.RegistrationAsync(arguments, report),
        "pipe-serve" => await Pipes.ServeAsync(arguments, report),
        "pipe-connect" => await Pipes.ConnectAsync(arguments, report),
        "pipe-squat" => Pipes.Squat(arguments, report),
        "service-install" => ServiceHost.Install(arguments, report),
        "service-rights" => ServiceHost.Rights(arguments, report),
        "service" => ServiceHost.Run(arguments, report),
        "provision" => Vaulting.Provision(arguments, report),
        "unwrap-copy" => Vaulting.UnwrapCopy(arguments, report),
        "files" => Files.Access(arguments, report),
        "protect-folder" => Files.Protect(arguments, report),
        "append-race" => Appending.Race(arguments, report),
        "append" => Appending.Write(arguments, report),
        "work" => await Libraries.WorkAsync(arguments, report),
        "settings" => await Libraries.SettingsAsync(arguments, report),
        "crash" => Libraries.Crash(arguments, report),
        "search" => Libraries.Search(arguments, report),
        "roots" => await Trust.HostsAsync(arguments, report),
        "plant-root" => await Trust.PlantAsync(arguments, report),
        _ => throw new ArgumentException($"Unknown experiment '{arguments.Command}'"),
    };
}
catch (Exception exception)
{
    report.Add("FAILED", $"{exception.GetType().Name}: {exception.Message}");
    return 70;
}

// A program that another user starts inherits a TEMP that it cannot write to.
void UseOwnTemporaryFolder()
{
    try
    {
        File.Delete(Path.GetTempFileName());
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
    {
        var folder = Path.GetDirectoryName(arguments.Get("out")) ?? Environment.CurrentDirectory;
        Environment.SetEnvironmentVariable("TMP", folder);
        Environment.SetEnvironmentVariable("TEMP", folder);
    }
}

int WhoAmI()
{
    Protection.Describe(report);
    return 0;
}

int Console1()
{
    report.Add("console", Terminal.Describe());
    return 0;
}
