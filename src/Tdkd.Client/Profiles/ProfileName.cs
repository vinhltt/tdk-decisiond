using Tdkd.Contracts;

namespace Tdkd.Client.Profiles;

internal static class ProfileName
{
    private const int MaxLength = 128;

    /// <summary>
    /// Checks a name before it goes into a request header. Whether such a profile exists is for the broker to say.
    /// </summary>
    /// <param name="source">Names the place the value came from in the error message.</param>
    /// <exception cref="ClientException">The value cannot be a profile name.</exception>
    public static string Require(string name, string source) =>
        name.Length is > 0 and <= MaxLength && name.All(c => c is > ' ' and <= '~')
            ? name
            : throw new ClientException(
                ExitCodes.ProfileInvalid,
                $"{source} does not hold a valid profile name; a name has no spaces and only printable ASCII characters");
}
