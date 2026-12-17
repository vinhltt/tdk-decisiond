namespace Tdkd.Contracts.Configuration;

/// <summary>
/// The rule for names that people give to profiles and declared endpoints. The broker checks a name when it is created and
/// the client before it sends one, so a name is always safe in a request header, on a command line and in a terminal.
/// </summary>
public static class EntryName
{
    /// <summary>Worded to follow "a name has".</summary>
    public const string Rule = "1 to 64 letters, digits, dots, dashes or underscores, and starts with a letter or a digit";

    private const int MaxLength = 64;

    public static bool IsValid(string name) =>
        name.Length is > 0 and <= MaxLength
        && char.IsAsciiLetterOrDigit(name[0])
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}
