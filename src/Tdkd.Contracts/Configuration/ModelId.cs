namespace Tdkd.Contracts.Configuration;

/// <summary>
/// The rule for the id of a model. Each provider has its own spelling, so this only keeps out what no id contains and what
/// would be unsafe in a terminal, a log or a settings file.
/// </summary>
public static class ModelId
{
    public const int MaxLength = 200;

    public static bool IsValid(string id) => id.Length is > 0 and <= MaxLength && id.All(c => c is > ' ' and <= '~');
}
