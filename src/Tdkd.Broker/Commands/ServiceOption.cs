using System.CommandLine;

namespace Tdkd.Broker.Commands;

/// <summary>
/// Makes a command work on the vault of the broker service instead of the one of the user. <see cref="OpenVault"/> looks
/// for it, so a command only has to offer it.
/// </summary>
internal sealed class ServiceOption : Option<bool>
{
    public const string OptionName = "--service";

    public ServiceOption()
        : base(OptionName) =>
        Description = "Work on the vault of the broker service; needs administrator rights";

    public static bool IsSetIn(ParseResult parsed) =>
        parsed.CommandResult.Command.Options.OfType<ServiceOption>().SingleOrDefault() is { } option && parsed.GetValue(option);
}
