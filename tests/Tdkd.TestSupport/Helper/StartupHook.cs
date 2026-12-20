using Tdkd.TestSupport.Helper;

/// <summary>
/// A library that the variable <c>DOTNET_STARTUP_HOOKS</c> adds to a .NET program. The runtime looks for a class of exactly this
/// name in no namespace, and calls it before the program itself runs.
/// </summary>
public static class StartupHook
{
    private const string FileVariable = "TDKD_TEST_STARTUP_HOOK_FILE";

    /// <param name="file">Written by every program that loads the library.</param>
    public static IReadOnlyDictionary<string, string?> VariablesFor(string file) =>
        new Dictionary<string, string?> { ["DOTNET_STARTUP_HOOKS"] = HelperProgram.AssemblyFile, [FileVariable] = file };

    public static void Initialize()
    {
        if (Environment.GetEnvironmentVariable(FileVariable) is { Length: > 0 } file)
        {
            File.AppendAllText(file, $"{Environment.ProcessPath}\n");
        }
    }
}
