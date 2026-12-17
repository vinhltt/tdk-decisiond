using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;

namespace Tdkd.Broker.Platform.Linux;

/// <summary>The systemd unit of the service: what it runs, as whom, and what it cannot reach.</summary>
internal static class SystemdUnit
{
    public const string Name = "tdkd-broker.service";

    public const string FilePath = $"/etc/systemd/system/{Name}";

    /// <summary>Name of the credential that holds the identity. It is encrypted along with it.</summary>
    public const string CredentialName = "identity";

    /// <summary>
    /// Where systemd puts the decrypted identity: memory that only the account of the service can read. The path follows
    /// from the name of the unit, so the service needs no variable to find it.
    /// </summary>
    public const string CredentialPath = $"/run/credentials/{Name}/{CredentialName}";

    /// <summary>The identity, encrypted by <c>systemd-creds</c>.</summary>
    public const string EncryptedIdentityFile = "identity.cred";

    /// <summary>The identity as it is, for a machine that cannot encrypt it. Only its owner can read the file.</summary>
    public const string PlainIdentityFile = "identity.key";

    private const string EncryptedIdentitySetting = $"LoadCredentialEncrypted={CredentialName}:";

    // systemd ignores a setting that starts with "X-". The service looks at the file itself.
    private const string PlainIdentitySetting = "X-IdentityFile=";

    // Starting again cannot help when one of these is the reason.
    private static readonly int[] FinalExitCodes =
    [
        ExitCodes.InvalidUsage, ExitCodes.NoTerminal, ExitCodes.VaultRollback, ExitCodes.WrongUnlockSecret,
        ExitCodes.KeySourceRejected, ExitCodes.UnsafeEnvironment,
    ];

    public static string Render(string program, ServicePaths paths, IdentityProtection identity)
    {
        var identitySetting = identity switch
        {
            IdentityProtection.Encrypted =>
                $"{EncryptedIdentitySetting}{Path.Combine(paths.DataDirectory, EncryptedIdentityFile)}",
            IdentityProtection.FilePermissions =>
                $"{PlainIdentitySetting}{Path.Combine(paths.DataDirectory, PlainIdentityFile)}",
            _ => "# There is none, because no key was stored yet.",
        };
        return $"""
            # Written by 'tdkd-broker service install' and replaced by it. Put changes into a drop-in file:
            # sudo systemctl edit {Name}

            [Unit]
            Description=tdkd broker, which keeps provider keys and adds them to requests
            Documentation=https://github.com/vinhltt/tdk-decisiond
            # There is nothing to serve before the first key is stored with 'tdkd-broker provision'.
            ConditionPathExists={Path.Combine(paths.DataDirectory, VaultStore.FileName)}
            StartLimitIntervalSec=300
            StartLimitBurst=5

            [Service]
            Type=notify
            ExecStart={program} service run
            User={BrokerAddress.ServiceAccount}
            Group={BrokerAddress.ServiceAccount}
            UMask=0077
            RuntimeDirectory={Path.GetFileName(paths.RuntimeDirectory)}
            RuntimeDirectoryMode=0755
            StateDirectory={Path.GetFileName(paths.DataDirectory)}
            StateDirectoryMode=0700

            # The identity that opens the vault.
            {identitySetting}

            Restart=on-failure
            RestartSec=5
            RestartPreventExitStatus={string.Join(' ', FinalExitCodes)}
            TimeoutStartSec=30
            TimeoutStopSec=20

            # The service takes no setting from its environment.
            UnsetEnvironment=HOME USER LOGNAME LANG LC_ALL TERM TZ
            UnsetEnvironment=XDG_CONFIG_HOME XDG_DATA_HOME XDG_STATE_HOME XDG_RUNTIME_DIR
            StandardInput=null

            # Nobody but root looks into the process.
            LimitCORE=0
            ProtectProc=invisible
            KeyringMode=private

            # It can gain no rights, and it has none to begin with.
            NoNewPrivileges=yes
            CapabilityBoundingSet=
            AmbientCapabilities=
            RestrictSUIDSGID=yes
            RestrictNamespaces=yes
            RestrictRealtime=yes
            LockPersonality=yes

            # It sees the system read-only and no file of a user, and it runs no other program.
            ProtectSystem=strict
            ProtectHome=yes
            PrivateTmp=yes
            PrivateDevices=yes
            PrivateIPC=yes
            RemoveIPC=yes
            NoExecPaths=/
            ExecPaths={program}

            # It leaves the kernel and the machine alone.
            ProtectClock=yes
            ProtectControlGroups=yes
            ProtectHostname=yes
            ProtectKernelLogs=yes
            ProtectKernelModules=yes
            ProtectKernelTunables=yes
            MemoryDenyWriteExecute=yes
            RestrictAddressFamilies=AF_UNIX AF_INET AF_INET6
            SystemCallArchitectures=native
            SystemCallFilter=@system-service

            [Install]
            WantedBy=multi-user.target

            """.ReplaceLineEndings("\n");
    }

    /// <summary>Reads from the text of an installed unit what anybody may know about the identity.</summary>
    public static IdentityProtection IdentityOf(string unit)
    {
        var lines = unit.Split('\n');
        return lines.Any(line => line.StartsWith(EncryptedIdentitySetting, StringComparison.Ordinal))
            ? IdentityProtection.Encrypted
            : lines.Any(line => line.StartsWith(PlainIdentitySetting, StringComparison.Ordinal))
                ? IdentityProtection.FilePermissions
                : IdentityProtection.None;
    }
}
