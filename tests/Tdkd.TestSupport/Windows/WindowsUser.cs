namespace Tdkd.TestSupport.Windows;

/// <summary>An account of this computer that exists only for the tests, with the password that starts programs as that user.</summary>
public sealed class WindowsUser
{
    private WindowsUser(string name, string password)
    {
        Name = name;
        Password = password;
    }

    public string Name { get; }

    internal string Password { get; }

    /// <param name="variable">
    /// Names a file that <c>Export-Clixml</c> wrote. Windows encrypted the password in it for the user who runs the tests.
    /// </param>
    /// <returns>Null when the variable is not set.</returns>
    public static async Task<WindowsUser?> FromVariableAsync(string variable)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable)))
        {
            return null;
        }

        var read = await ProcessRunner.RunAsync("pwsh",
        [
            "-NoProfile", "-NonInteractive", "-Command",
            $"$credential = (Import-Clixml $env:{variable}).GetNetworkCredential(); $credential.UserName; $credential.Password",
        ]);
        return read.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is [var name, var password]
            ? new WindowsUser(name, password)
            : throw new InvalidOperationException($"{variable} names no file with a user: {read.StandardError}");
    }

    /// <summary>Keeps the password out of assertion messages.</summary>
    public override string ToString() => Name;
}
