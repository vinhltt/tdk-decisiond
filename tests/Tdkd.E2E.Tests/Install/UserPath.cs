using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Tdkd.E2E.Tests.Install;

/// <summary>The PATH of the Windows user as it is stored. Disposing puts the value back that was there at the start.</summary>
[SupportedOSPlatform("windows")]
internal sealed class UserPath : IDisposable
{
    private const string Name = "Path";

    private readonly object? _value;
    private readonly RegistryValueKind _kind;

    public UserPath()
    {
        using var environment = Open();
        _value = environment.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        _kind = _value is null ? RegistryValueKind.ExpandString : environment.GetValueKind(Name);
    }

    public static IReadOnlyList<string> Entries
    {
        get
        {
            using var environment = Open();
            var value = environment.GetValue(Name, "", RegistryValueOptions.DoNotExpandEnvironmentNames);
            return ((string)value!).Split(';', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public static void Set(string value)
    {
        using var environment = Open();
        environment.SetValue(Name, value, RegistryValueKind.ExpandString);
    }

    public void Dispose()
    {
        using var environment = Open();
        if (_value is null)
        {
            environment.DeleteValue(Name, throwOnMissingValue: false);
        }
        else
        {
            environment.SetValue(Name, _value, _kind);
        }
    }

    private static RegistryKey Open() => Registry.CurrentUser.OpenSubKey("Environment", writable: true)!;
}
