# Install and update

This page covers installing `tdkd` and `tdkd-broker`, checking a download, updating, and removing everything again.

<!-- pending: first release -->
No release has been published yet. The commands on this page work from the first release on. Until then, [build the programs from source](../README.md#build-from-source).

## Install on Linux and macOS

Run this as your own user. You need `curl` and `openssl`.

```sh
curl -fsSL https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.sh | sh
```

Both programs go into `~/.local/bin`. If that folder is not in your `PATH`, the script tells you what to add. Open a new terminal and check:

```sh
tdkd --version
tdkd-broker --version
```

Then create your vault, as [Setup and unlock](setup-and-unlock.md) describes.

The Linux programs are static, so they also run on distributions without glibc, such as Alpine.

## Install on Windows

Run this in PowerShell 7 or Windows PowerShell 5.1, as your own user:

```powershell
irm https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.ps1 | iex
```

Both programs go into `%LOCALAPPDATA%\tdkd\bin`, and the script adds that folder to your `PATH`. Open a new terminal afterwards.

## Install a fixed version

Add the version when you do not want the newest release, for example to keep several machines the same.

```sh
curl -fsSL https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.sh | sh -s -- --version 1.0.0
```

```powershell
& ([scriptblock]::Create((irm https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.ps1))) -Version 1.0.0
```

## Install for the broker service

The [broker service](provision-l2.md) on Linux and macOS needs the programs in a folder that only the administrator can change. This installs them into `/usr/local/bin` on Linux and into `/opt/tdkd/bin` on macOS:

```sh
curl -fsSL https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.sh | sudo sh -s -- --system
```

The script refuses a folder that another account could change, because whoever can replace the broker can take its keys.

On macOS, the script also writes `/etc/paths.d/tdkd`, so a new terminal window finds the programs. If you installed them for your own user before, remove that copy: two copies are easy to mix up.

<!-- pending: windows -->
On Windows, `-System` installs into `%ProgramFiles%\tdkd`, where only administrators can change the programs. Run it in a PowerShell that you started with "Run as administrator". The service itself does not exist on Windows yet, so there is no reason to do this today.

```powershell
& ([scriptblock]::Create((irm https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.ps1))) -System
```

## What the install script checks

You do not have to do anything for these checks. Nothing is installed when one of them fails.

1. The signature of the checksum list, `SHA256SUMS`, against a public key that is part of the script. No option and no variable changes that key.
2. The SHA-256 checksum of both programs against that list.
3. The version that both programs print, against the version that was asked for. This catches an old release that is served under a new number.

Some things remain that the script cannot check:

- **The script itself** comes from GitHub over HTTPS and is not signed. If you would rather read it first, download it, read it and run the file.
- **An older release.** Whoever controls the answer to "which release is the newest?" can name an older release that was really signed. A first installation cannot notice that. Compare the version with [the releases page](https://github.com/vinhltt/tdk-decisiond/releases), or name the version yourself. `tdkd-broker update` does not go back to an older version on its own.
- **A mirror.** The variable `TDKD_INSTALL_BASE_URL` makes the script load from another address. A mirror can offer only files that were signed with the same key, but it can offer old ones.

## Check a release by hand

Do this when you want proof that does not depend on the install script. GitHub keeps a signed record of which workflow built each program:

```sh
gh attestation verify ~/.local/bin/tdkd-broker --repo vinhltt/tdk-decisiond
gh attestation verify ~/.local/bin/tdkd --repo vinhltt/tdk-decisiond
```

You can also check the signature with OpenSSL. Download `SHA256SUMS`, `SHA256SUMS.sig` and the programs of a release into one folder, and take the public key [from this repository](../eng/release-signing-key.pub.pem):

```sh
openssl dgst -sha256 -verify release-signing-key.pub.pem -signature SHA256SUMS.sig SHA256SUMS
sha256sum --check --ignore-missing SHA256SUMS
```

## Warnings of macOS and Windows

- **macOS:** the programs are signed ad hoc and are not notarized by Apple. Gatekeeper rejects a copy that is marked as downloaded with a browser, so macOS can refuse to open it. Install with the script, which checks the release signature itself. We have not tried a download with a real browser.
- **Windows:** the programs have no Authenticode signature, so SmartScreen can warn about a copy you download with a browser. Install with the script. <!-- pending: windows -->

## Update

`tdkd status` prints an `update:` line when a newer release exists. It asks GitHub at most once a day. To install it, run this in your own terminal:

```sh
tdkd-broker update
```

The command checks the signature, the checksums and the version, replaces both programs, and stops your broker, because the old one would go on running the old version. Unlock again afterwards. If the broker runs as a service, update as administrator; the service then starts again by itself:

```sh
sudo tdkd-broker update
```

On macOS, write `sudo /opt/tdkd/bin/tdkd-broker update`.

The automatic restart of a real service by `update` has only been tested with a stand-in for the service so far. Check with `tdkd-broker service status` afterwards.

To install a certain version, name it. This is also the only way to go back to an older one:

```sh
tdkd-broker update --version 1.0.0
```

With `--force`, the command installs a version again that is already there, for example to repair a damaged file.

Two more things to do after an update:

- **Write the skill again**, because it describes the commands of one version. `--force` is needed to replace the files of the older version, and it also replaces changes you made by hand:

  ```sh
  tdkd skill install --agent claude --global --force
  ```

- **Install security updates soon.** OpenSSL and musl are part of the Linux programs. An update of your distribution does not fix them; only a new release of `tdkd` does.

## Remove

Run the commands that fit your installation. The second step deletes your vault for good, with every key in it.

1. Stop the broker and delete the programs:

   ```sh
   tdkd-broker lock
   rm ~/.local/bin/tdkd ~/.local/bin/tdkd-broker
   ```

2. Delete the vault, the settings and the audit log. [Setup and unlock](setup-and-unlock.md#where-the-files-are) lists these folders for each system.

   ```sh
   rm -r ~/.local/share/tdkd ~/.local/state/tdkd ~/.config/tdkd
   ```

3. If you installed the service, remove it before its programs. You are asked whether to delete its vault.

   ```sh
   sudo tdkd-broker service uninstall
   sudo rm /usr/local/bin/tdkd /usr/local/bin/tdkd-broker
   ```

   On macOS:

   ```sh
   sudo /opt/tdkd/bin/tdkd-broker service uninstall
   sudo rm -r /opt/tdkd /etc/paths.d/tdkd
   ```

4. Delete the skill folders that `tdkd skill install` wrote: `.claude/skills/tdkd` or `.agents/skills/tdkd`, in a project or in your home folder.

Deleting a vault does not revoke a key. Revoke keys you no longer need at their providers.
