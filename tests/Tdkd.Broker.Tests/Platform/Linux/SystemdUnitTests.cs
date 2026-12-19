using Tdkd.Broker.Hardening;
using Tdkd.Broker.Platform;
using Tdkd.Broker.Platform.Linux;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Tests.Platform.Linux;

public class SystemdUnitTests
{
    private static readonly ServicePaths Paths = ServicePaths.For(OsFamily.Linux);

    [Theory]
    [InlineData("User=_tdkd")]
    [InlineData("ExecStart=/usr/local/bin/tdkd-broker service run")]
    [InlineData("RuntimeDirectory=tdkd")]
    [InlineData("StateDirectory=tdkd")]
    [InlineData("StateDirectoryMode=0700")]
    [InlineData("NoNewPrivileges=yes")]
    [InlineData("CapabilityBoundingSet=")]
    [InlineData("ProtectSystem=strict")]
    [InlineData("ProtectHome=yes")]
    [InlineData("PrivateTmp=yes")]
    [InlineData("PrivateDevices=yes")]
    [InlineData("SystemCallFilter=@system-service")]
    [InlineData("LimitCORE=0")]
    [InlineData("Restart=on-failure")]
    public void The_service_runs_under_its_own_account_and_is_locked_in(string setting) =>
        Assert.Contains(setting, Render(IdentityProtection.Encrypted).Split('\n'));

    [Fact]
    public void Every_line_is_a_section_a_setting_or_a_comment() => Assert.All(
        Render(IdentityProtection.Encrypted).Split('\n').Where(line => line.Length > 0),
        line => Assert.Matches(@"^(#.*|\[(Unit|Service|Install)\]|[A-Za-z-]+=\S*.*)$", line));

    [Fact]
    public void Every_variable_the_program_could_read_is_removed_except_the_address_of_systemd()
    {
        var removed = Render(IdentityProtection.Encrypted).Split('\n')
            .Where(line => line.StartsWith("UnsetEnvironment=", StringComparison.Ordinal))
            .SelectMany(line => line.Split('=')[1].Split(' '));

        Assert.Equal(
            EnvironmentPolicy.AllowedNames.Except(removed).Order(), ["NOTIFY_SOCKET", "SUDO_UID"]);
    }

    [Fact]
    public void An_encrypted_identity_is_decrypted_by_systemd_into_the_path_the_service_reads()
    {
        var unit = Render(IdentityProtection.Encrypted);

        Assert.Contains("LoadCredentialEncrypted=identity:/var/lib/tdkd/identity.cred\n", unit);
        Assert.Equal("/run/credentials/tdkd-broker.service/identity", SystemdUnit.CredentialPath);
    }

    [Theory]
    [InlineData((int)IdentityProtection.None)]
    [InlineData((int)IdentityProtection.FilePermissions)]
    [InlineData((int)IdentityProtection.Encrypted)]
    public void The_unit_tells_everybody_how_the_identity_is_kept(int identity) =>
        Assert.Equal((IdentityProtection)identity, SystemdUnit.IdentityOf(Render((IdentityProtection)identity)));

    private static string Render(IdentityProtection identity) =>
        SystemdUnit.Render("/usr/local/bin/tdkd-broker", Paths, identity);
}
