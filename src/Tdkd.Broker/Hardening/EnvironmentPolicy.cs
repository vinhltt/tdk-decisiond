namespace Tdkd.Broker.Hardening;

/// <summary>
/// Which environment variables the broker keeps. The constructor in <c>Native/early-hardening.h</c> applies the same rules
/// before the runtime starts; this copy checks its work and tells commands which names are acceptable.
/// </summary>
internal static class EnvironmentPolicy
{
    public const string KeyVariableOption = "--key-env";

    /// <summary>
    /// The only variables the broker reads: where the user's files are, how to talk to the terminal, the socket a service
    /// manager listens on, and who called sudo.
    /// </summary>
    public static IReadOnlyList<string> AllowedNames { get; } =
    [
        "HOME", "USER", "LOGNAME", "LANG", "LC_ALL", "TERM", "TZ",
        "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_STATE_HOME", "XDG_RUNTIME_DIR",
        "NOTIFY_SOCKET", "SUDO_UID",
    ];

    /// <summary>Variables that change what code a process loads or how the runtime and OpenSSL behave.</summary>
    public static IReadOnlyList<string> RefusedPrefixes { get; } = ["LD_", "DYLD_", "DOTNET_", "COMPlus_", "OPENSSL_", "SSL_"];

    public static IReadOnlyList<string> RefusedNames { get; } = ["SSLKEYLOGFILE"];

    /// <summary>Variables that send traffic through a proxy, in either spelling.</summary>
    public const string RefusedSuffix = "_PROXY";

    /// <summary>
    /// Shown when <c>--key-env</c> got something that is no variable. It does not repeat what was given, because that may be a
    /// key. The constructor says the same.
    /// </summary>
    public const string PastedKeyAdvice =
        "--key-env takes the name of an environment variable, and there is no variable of the name that was given. It is not "
        + "repeated here. If it was a key, it may be in the history of your shell now: remove it from there, and replace the "
        + "key at its provider";

    /// <summary>True when a shell accepts the name: letters, digits and underscores, not starting with a digit.</summary>
    public static bool IsName(string text) =>
        text.Length > 0 && !char.IsAsciiDigit(text[0]) && text.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>
    /// True when the name is also written the way variables usually are, in capital letters. Some keys are valid names, but
    /// hardly any is written like that.
    /// </summary>
    public static bool IsUsualName(string text) => IsName(text) && !text.Any(char.IsAsciiLetterLower);

    /// <summary>
    /// True when a key must never be read from a variable of this name, and no helper program may get it either. For
    /// <c>--key-env</c>, the constructor also refuses <see cref="AllowedNames"/>: they stay in the environment, where a key
    /// must not be.
    /// </summary>
    public static bool IsRefusedKeyVariable(string name) =>
        name.Length == 0
        || name.Contains('=')
        || RefusedPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        || RefusedNames.Contains(name, StringComparer.OrdinalIgnoreCase)
        || name.EndsWith(RefusedSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the names given with <c>--key-env</c>, read the way the constructor reads them: it cannot use the command
    /// line parser, so it accepts the option anywhere before a bare <c>--</c>. The constructor moves the values of these
    /// variables out of the environment; <see cref="EnvironBlock"/> reads them.
    /// </summary>
    /// <param name="arguments">The command line without the program name.</param>
    public static IReadOnlyList<string> KeyVariablesNamedBy(IReadOnlyList<string> arguments)
    {
        var names = new List<string>();
        for (var index = 0; index < arguments.Count && arguments[index] != "--"; index++)
        {
            var argument = arguments[index];
            if (!argument.StartsWith(KeyVariableOption, StringComparison.Ordinal))
            {
                continue;
            }

            var rest = argument[KeyVariableOption.Length..];
            if (rest.Length > 0 && rest[0] is '=' or ':')
            {
                names.Add(rest[1..]);
            }
            else if (rest.Length == 0 && ++index < arguments.Count)
            {
                names.Add(arguments[index]);
            }
        }

        return names;
    }

    /// <summary>Returns the variables that are present although neither the allowlist nor a key option names them.</summary>
    public static IReadOnlyList<string> UnexpectedNames(IEnumerable<string> present, IEnumerable<string> keyVariables)
    {
        var expected = new HashSet<string>(AllowedNames.Concat(keyVariables), StringComparer.Ordinal);
        return [.. present.Where(name => !expected.Contains(name))];
    }
}
