using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Tdkd.E2E.Tests.Install;

/// <summary>
/// The PATH of the Windows user or of the computer as it is stored. Disposing puts the value back that was there at the start.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class StoredPath : IDisposable
{
    private const string Name = "Path";

    private readonly RegistryKey _hive;
    private readonly string _key;
    private readonly object? _value;
    private readonly RegistryValueKind _kind;

    private StoredPath(RegistryKey hive, string key)
    {
        (_hive, _key) = (hive, key);
        using var environment = Open(writable: false);
        _value = environment.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        _kind = _value is null ? RegistryValueKind.ExpandString : environment.GetValueKind(Name);
    }

    public static StoredPath OfUser() => new(Registry.CurrentUser, "Environment");

    public static StoredPath OfComputer() =>
        new(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");

    public IReadOnlyList<string> Entries
    {
        get
        {
            using var environment = Open(writable: false);
            var value = environment.GetValue(Name, "", RegistryValueOptions.DoNotExpandEnvironmentNames);
            return ((string)value!).Split(';', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    public void Set(string value)
    {
        using var environment = Open(writable: true);
        environment.SetValue(Name, value, RegistryValueKind.ExpandString);
    }

    public void Dispose()
    {
        using var environment = Open(writable: true);
        if (_value is null)
        {
            environment.DeleteValue(Name, throwOnMissingValue: false);
        }
        else
        {
            environment.SetValue(Name, _value, _kind);
        }
    }

    private RegistryKey Open(bool writable) => _hive.OpenSubKey(_key, writable)!;
}
