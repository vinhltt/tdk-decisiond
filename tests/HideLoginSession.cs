using System.Runtime.CompilerServices;
using Tdkd.TestSupport;

/// <summary>Part of every test project, so that it runs before any of their code.</summary>
internal static class HideLoginSession
{
    [ModuleInitializer]
    internal static void Run() => LoginSession.Hide();
}
