namespace Tdkd.Broker.KeySources;

internal static class VariableName
{
    /// <summary>
    /// Returns the words that stand for a variable in a message. A name that no shell accepts is not repeated, because it may
    /// be a key that was pasted in place of the name.
    /// </summary>
    public static string Describe(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? $"the environment variable {name}"
            : "an environment variable with an unusual name (see the vault)";
}
