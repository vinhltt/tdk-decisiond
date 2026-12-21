using Tdkd.Broker.Hardening;

namespace Tdkd.Broker.KeySources;

/// <summary>
/// How messages speak of a variable whose name the user gave. It may be a key that was pasted in place of the name, so only
/// what is written like the name of a variable is repeated. A vault can hold such a key from a time when it was not refused yet.
/// </summary>
internal static class VariableName
{
    /// <summary>What to do about a name that is not shown.</summary>
    public const string AdviceOnHidden =
        "A name that is not shown may be a key that was pasted in its place. If it is one, replace it at its provider, and "
        + "remove it from the history of your shell. Then choose the source of the key again with 'tdkd-broker key add'.";

    public static bool MayBeShown(string name) => EnvironmentPolicy.IsUsualName(name);

    /// <summary>Returns the words that stand for a variable in a message.</summary>
    public static string Describe(string name) => MayBeShown(name)
        ? $"the environment variable {name}"
        : "an environment variable whose name is not shown";
}
