using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Platform.MacOS;

/// <summary>The launchd job of the service: what it runs, as whom, and when.</summary>
internal static class LaunchdJob
{
    public const string Label = "tdkd-broker";

    public const string FilePath = $"/Library/LaunchDaemons/{Label}.plist";

    /// <summary>How launchd names the job in its commands.</summary>
    public const string Target = $"system/{Label}";

    /// <summary>In the data folder, where the service's own messages go. Nobody else can read them.</summary>
    public const string LogFile = "service.log";

    /// <summary>
    /// In the runtime folder: the number of the process that serves requests. launchd knows that a process runs, but not that
    /// it serves, and a broker that fails at every start runs for a moment each time.
    /// </summary>
    public const string ServingFile = "serving";

    private const string StartSetting = "<key>RunAtLoad</key>";

    /// <param name="hasVault">
    /// There is nothing to serve before the first key is stored. Until then launchd knows the job and leaves it alone.
    /// </param>
    public static string Render(string program, ServicePaths paths, bool hasVault)
    {
        // launchd starts a job again after any failure and never gives up. A service that was told to stop ends without one.
        var start = hasVault
            ? $"""

                  {StartSetting}
                  <true/>
                  <key>KeepAlive</key>
                  <dict>
                    <key>SuccessfulExit</key>
                    <false/>
                  </dict>
                """
            : "";
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <!-- Written by 'tdkd-broker service install' and replaced by it. -->
            <plist version="1.0">
            <dict>
              <key>Label</key>
              <string>{Label}</string>
              <key>ProgramArguments</key>
              <array>
                <string>{program}</string>
                <string>service</string>
                <string>run</string>
              </array>
              <key>UserName</key>
              <string>{BrokerAddress.ServiceAccount}</string>
              <key>GroupName</key>
              <string>{BrokerAddress.ServiceAccount}</string>{start}
              <key>ThrottleInterval</key>
              <integer>10</integer>
              <key>ExitTimeOut</key>
              <integer>20</integer>
              <key>ProcessType</key>
              <string>Interactive</string>
              <key>Umask</key>
              <integer>{0b000_111_111}</integer>
              <key>WorkingDirectory</key>
              <string>/</string>
              <key>StandardOutPath</key>
              <string>{paths.DataDirectory}/{LogFile}</string>
              <key>StandardErrorPath</key>
              <string>{paths.DataDirectory}/{LogFile}</string>
              <key>HardResourceLimits</key>
              <dict>
                <key>Core</key>
                <integer>0</integer>
              </dict>
            </dict>
            </plist>

            """.ReplaceLineEndings("\n");
    }

    /// <summary>Looks for the job in the list of those that an administrator switched off.</summary>
    /// <param name="switches">What <c>launchctl print-disabled system</c> prints, one job per line.</param>
    public static bool IsSwitchedOff(string switches) => switches.Split('\n')
        .Select(line => line.Split("=>", StringSplitOptions.TrimEntries))
        .Any(parts => parts is [$"\"{Label}\"", "disabled" or "true"]);

    /// <summary>Reads from the text of an installed job what anybody may know: whether it has something to serve.</summary>
    public static bool HasVault(string job) => job.Contains(StartSetting, StringComparison.Ordinal);
}
