using System.Globalization;

namespace WindowsSpike;

/// <summary>Attacks on a broker of the same user. Target and attacker are separate processes of whoever runs this.</summary>
internal static class SameUserSuite
{
    public static int Run(Arguments arguments, Report report)
    {
        var folder = arguments.Require("folder");
        Protection.Describe(report);
        foreach (var arm in (string[])["default", "no-memory-access", "no-owner-rights"])
        {
            report.Add($"===== list '{arm}', set by the process itself", "");
            Guard(report, () => Attack(report, folder, arm));
        }

        foreach (var arm in (string[])["no-memory-access", "no-owner-rights"])
        {
            report.Add($"===== handle opened before the list '{arm}' was set", "");
            Guard(report, () => AttackEarly(report, folder, arm));
        }

        foreach (var arm in (string[])["strict", "unprotected"])
        {
            report.Add($"===== unlock through a launcher, {arm}", "");
            Guard(report, () => AttackLaunched(report, folder, arm));
        }

        foreach (var arm in (string[])["strict", "default"])
        {
            report.Add($"===== key handed over through an anonymous pipe, {arm}", "");
            Guard(report, () => AttackHandOver(report, folder, arm));
        }

        return 0;
    }

    private static void Guard(Report report, Action work)
    {
        try
        {
            work();
        }
        catch (Exception exception)
        {
            report.Add("FAILED", $"{exception.GetType().Name}: {exception.Message}");
        }
    }

    private static string Self(string command) => $"\"{Environment.ProcessPath}\" {command}";

    private static (Native.ProcessInformation Process, string Truth) StartTarget(string folder, string arm, string? go)
    {
        var name = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        var process = Spawner.Start(
            Self($"hold --arm {arm} --truth {name}.truth --ready {name}.ready --out {name}.out" + (go is null ? "" : $" --go {go}")),
            new SpawnOptions { Flags = Native.CreateNoWindow });
        if (Wait.ReadFile($"{name}.ready" + (go is null ? "" : ".waiting"), 15_000) is null)
        {
            throw new TimeoutException("The target did not start");
        }

        return (process, name + ".truth");
    }

    private static void Attack(Report report, string folder, string arm)
    {
        var (target, truth) = StartTarget(folder, arm, null);
        report.Add("target", File.ReadAllText(Path.ChangeExtension(truth, ".out")).ReplaceLineEndings("; "));
        RunProbe(report, folder, target.ProcessId, truth, "--reopen");
        End(target);
    }

    private static void RunProbe(Report report, string folder, uint processId, string truth, string options)
    {
        var file = Path.Combine(folder, $"{Guid.NewGuid():N}.probe");
        var probe = Spawner.Start(
            Self($"probe --pid {processId} --truth {truth} --out {file} {options}"),
            new SpawnOptions { Flags = Native.CreateNoWindow });
        var code = Spawner.WaitForExit(probe.Process, 60_000);
        foreach (var line in File.Exists(file) ? File.ReadAllLines(file) : ["no result"])
        {
            var parts = line.Split(" = ", 2);
            report.Add("  " + parts[0], parts.Length > 1 ? parts[1] : "");
        }

        report.Add("  probe.exit", code);
    }

    private static void AttackEarly(Report report, string folder, string arm)
    {
        var go = Path.Combine(folder, $"{Guid.NewGuid():N}.go");
        var (target, truth) = StartTarget(folder, arm, go);
        var sentinel = File.ReadAllBytes(truth);
        report.Add("  old handle", Memory.ReadWithOldHandle(target.ProcessId, sentinel, () =>
        {
            File.WriteAllText(go, "go");
            Wait.ReadFile(Path.ChangeExtension(truth, ".ready"), 10_000);
        }));
        End(target);
    }

    private static void AttackLaunched(Report report, string folder, string arm)
    {
        var name = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        var pipe = $"spike-unlock-{Guid.NewGuid():N}";
        var typed = Sentinel.Create();
        Environment.SetEnvironmentVariable("DOTNET_gcServer", "1");
        Environment.SetEnvironmentVariable("SAMPLE_VARIABLE", "sample");
        PtyRun run;
        try
        {
            run = Pty.Run(
                Self($"unlock --name {pipe} --truth {name}.truth --out {name}.out --seconds 240" + (arm == "strict" ? "" : " --unprotected 1")),
                "passphrase", [.. typed, (byte)'\r'], 20_000);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNET_gcServer", null);
            Environment.SetEnvironmentVariable("SAMPLE_VARIABLE", null);
        }

        report.Add("  launcher exit code", run.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "still running");
        report.Add("  launcher milliseconds", run.MillisecondsToExit);
        report.Add("  secret on screen", run.Screen.Contains(System.Text.Encoding.ASCII.GetString(typed), StringComparison.Ordinal));
        report.Add("  output of the child on screen", run.Screen.Contains("This line of the child", StringComparison.Ordinal));

        // The console is closed by now, so whatever answers here has survived it.
        report.Add("  answer after the console closed", Pipes.CallAsync(".", pipe, report).GetAwaiter().GetResult());
        foreach (var line in File.Exists(name + ".out") ? File.ReadAllLines(name + ".out") : [])
        {
            report.Add("    log", line);
        }

        var child = uint.Parse(
            File.ReadAllLines(name + ".out").First(line => line.StartsWith("launcher.child-pid", StringComparison.Ordinal)).Split(" = ")[1],
            CultureInfo.InvariantCulture);
        File.WriteAllText(Path.Combine(folder, $"launched-{arm}.pid"), child.ToString(CultureInfo.InvariantCulture));
        File.WriteAllText(Path.Combine(folder, $"launched-{arm}.name"), name);
        RunProbe(report, folder, child, name + ".truth", "--reopen");
        report.Add("  answer after the attack", Pipes.CallAsync(".", pipe, null).GetAwaiter().GetResult());
    }

    private static void AttackHandOver(Report report, string folder, string arm)
    {
        var name = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        var parent = Spawner.Start(
            Self($"hand-over --truth {name}.truth --out {name}.out --child-out {name}.child" + (arm == "strict" ? " --strict" : "")),
            new SpawnOptions { Flags = Native.CreateNoWindow });
        report.Add("  parent exit code", Spawner.WaitForExit(parent.Process, 20_000));
        foreach (var line in File.ReadAllLines(name + ".out").Concat(File.Exists(name + ".child") ? File.ReadAllLines(name + ".child") : ["no result"]))
        {
            report.Add("    log", line);
        }

        var child = uint.Parse(
            File.ReadAllLines(name + ".out").First(line => line.StartsWith("handover.child-pid", StringComparison.Ordinal)).Split(" = ")[1],
            CultureInfo.InvariantCulture);
        RunProbe(report, folder, child, name + ".truth", "");
    }

    private static void End(Native.ProcessInformation process)
    {
        try
        {
            System.Diagnostics.Process.GetProcessById((int)process.ProcessId).Kill();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended on its own.
        }
    }
}
