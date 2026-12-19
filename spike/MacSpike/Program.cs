using System.Runtime.Versioning;
using MacSpike;

[assembly: UnsupportedOSPlatform("windows")]

var options = args.Skip(1).Where(argument => argument.StartsWith("--", StringComparison.Ordinal))
    .Select(argument => argument.Split('=', 2))
    .GroupBy(parts => parts[0])
    .ToDictionary(group => group.Key, group => group.Last().Length == 2 ? group.Last()[1] : "");

try
{
    return args.FirstOrDefault() switch
    {
        "hold" => Hold.Run(options),
        "env-report" => EnvironmentReport.Run(options),
        "check" => await RuntimeCheck.RunAsync(options),
        "serve" => await PeerCommands.ServeAsync(options),
        "connect" => await PeerCommands.ConnectAsync(options),
        "bind" => PeerCommands.Bind(options),
        "prompt" => Prompt.Run(options),
        "file-rights" => FileRights.Run(options),
        "accounts" => Accounts.Run(options),
        _ => 64,
    };
}
catch (Exception exception)
{
    Console.Error.WriteLine($"macspike: {exception}");
    return 70;
}
