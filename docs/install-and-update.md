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

The [broker service](provision-l2.md) needs the programs in a folder that only an administrator can change. On Linux and macOS, this installs them into `/usr/local/bin` (Linux) or `/opt/tdkd/bin` (macOS):

```sh
/usr/bin/curl -q -fsSL https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.sh | /usr/bin/sudo /bin/sh -s -- --system
```

Write the whole paths, as above, and run the command from a shell you trust. `sudo` on macOS looks for a program in your own folders first, and any program of yours could stand in for `curl`, `sudo` or `sh`. `-q` keeps `curl` from reading a `.curlrc` of yours, which `sudo` can still find through your `HOME`. The script cannot protect itself from what runs before it starts: your shell, and the `curl` that fetches it. Once it runs with `--system`, it looks for tools only in `/usr/bin`, `/bin`, `/usr/sbin` and `/sbin`.

The script refuses a folder that another account could change, because whoever can replace the broker can take its keys. [What the install script checks](#what-the-install-script-checks) says which folders count.

On macOS, the script also writes `/etc/paths.d/tdkd`, so a new terminal window finds the programs. If you installed them for your own user before, remove that copy: two copies are easy to mix up.

On Windows, `-System` installs into `C:\Program Files\tdkd`, where only administrators can change the programs. Run it in a PowerShell that you started with "Run as administrator":

```powershell
& ([scriptblock]::Create((irm https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.ps1))) -System
```

## What the install script checks

You do not have to do anything for these checks. Nothing is installed when one of them fails.

1. The signature of the checksum list, `SHA256SUMS`, against a public key that is part of the script. No option and no variable changes that key.
2. The SHA-256 checksum of both programs against that list.
3. The version that both programs print, against the version that was asked for. This catches an old release that is served under a new number.
4. Who can change the install folder, on Linux, macOS and Windows, for your own folder as well as for `--system`. The script refuses it when another account could replace the programs there, and the message names the folder and the command that takes the access away. On Linux and macOS that covers the folder, every folder above it (the real place, when the folder is a link), and the access control list of each. A folder above that everybody may write to is fine when it has the sticky bit, as `/tmp` has, and a group of your own is fine too. A group counts as your own when it is your primary group in `/etc/passwd` and neither `/etc/passwd` nor `/etc/group` shows anybody else in it, which is what many distributions give every user. The group of root gets no exception: root alone in it, it counts as root's own, and with another member or another account that has it as primary group it does not. So a folder that your group may write to is refused when the group is `root`, `users` or `staff`, or when your account is not in `/etc/passwd`, because the files cannot show who else is in the group. On macOS no group counts as your own, because the members of a group are not kept in those files; the group of a folder there must not be able to write at all, and an access list entry for a group, `wheel` included, is refused as well. An entry for `root` or for you, as a user, is fine. If the folder is not yours, `chmod` and `setfacl` have to be run by its owner or by root, and the message says so. A link on the way counts as well: the link must belong to you or to root, and so must the folder that holds it, and the folders above that, because whoever can change the link can send the script somewhere else. A check that cannot be carried out, such as a tool that fails or a list that cannot be read, refuses as well: nothing is taken for safe because it could not be examined. This is judged before the script starts anything that is already in the folder, so a program that someone else could have replaced is never run, least of all as root, and the files it downloads stay in a staging folder inside the checked install folder, not in `TMPDIR`. The same holds for `tdkd-broker update`. To repair a refusal, take the access away with `chmod go-w <folder>`, or with `setfacl -b <folder>` on Linux or `chmod -N <folder>` on macOS when the folder has an access control list. The script asks `getfacl` whenever it exists. Without it, a list that shows as a plus sign in `ls -l` is refused with the advice to install it or to remove the list; where `ls` is the one of busybox, which shows no plus sign, a folder that its group may write to is refused the same way.
5. Whether the release is older than the programs that are installed. Without `--version` the script then refuses and names the version to ask for. With `--version` it goes back and says so.

If the script is cut off between replacing the two programs, for example by a power failure, run it again: both programs are then replaced as a pair. A staging folder named `.tdkd-install.*` that an earlier run left in the install folder is removed by the next run once it is an hour old.

If `tdkd-broker update` is cut off in the same way, run it again. On Windows, `tdkd-broker.exe` itself can be missing afterwards, because Windows cannot put a new file in the place of a running program in one step. Then run the install script again, the way you installed the programs. Your vault is not touched.

Some things remain that the script cannot check:

- **What runs before the script.** Your shell and `curl` start first, and the script cannot guard against them. For a system install, run the command from a shell you trust, with the whole paths shown for it above.
- **The script itself** comes from GitHub over HTTPS and is not signed. If you would rather read it first, download it, read it and run the file.
- **An older release.** Whoever controls the answer to "which release is the newest?" can name an older release that was really signed. When programs are installed, the script compares and refuses to go back on its own. A first installation cannot notice it. Compare the version with [the releases page](https://github.com/vinhltt/tdk-decisiond/releases), or name the version yourself. `tdkd-broker update` does not go back to an older version on its own either.
- **A mirror.** The variable `TDKD_INSTALL_BASE_URL` makes the script load from another address. A mirror can offer only files that were signed with the same key, but it can offer old ones.

## Check a release by hand

Do this when you want proof that does not depend on the install script. GitHub keeps a signed record of which workflow built each program, and the commands below accept only a program that the release workflow of this repository built from the tag of the version you installed. Replace `v1.0.0` with that version:

```sh
gh attestation verify ~/.local/bin/tdkd-broker --repo vinhltt/tdk-decisiond \
  --signer-workflow vinhltt/tdk-decisiond/.github/workflows/release.yml --source-ref refs/tags/v1.0.0
gh attestation verify ~/.local/bin/tdkd --repo vinhltt/tdk-decisiond \
  --signer-workflow vinhltt/tdk-decisiond/.github/workflows/release.yml --source-ref refs/tags/v1.0.0
```

The release workflow signs and publishes only a tag whose commit is on `main` and passed the CI of `main`. The record does not show that; the workflow enforces it.

You can also check the signature with OpenSSL. Download `SHA256SUMS`, `SHA256SUMS.sig` and the programs of a release into one folder, and take the public key [from this repository](../eng/release-signing-key.pub.pem):

```sh
openssl dgst -sha256 -verify release-signing-key.pub.pem -signature SHA256SUMS.sig SHA256SUMS
sha256sum --check --ignore-missing SHA256SUMS
```

On macOS, write `shasum -a 256` instead of `sha256sum`.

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

With `sudo`, the command does not stop a broker that you unlocked under your own account. Run `tdkd-broker lock` and then `tdkd-broker unlock`, without `sudo`, to start the new version.

On Linux and macOS, the automatic restart of a real service by `update` has only been tested with a stand-in for the service so far. Check with `tdkd-broker service status` afterwards.

On Windows, only the programs in `C:\Program Files\tdkd` update the service. Run this in a PowerShell that you started with "Run as administrator". If you also have the programs in your own folder, update those afterwards, as yourself.

```powershell
& "C:\Program Files\tdkd\tdkd-broker.exe" update
```

To install a certain version, name it. Without a version, neither `update` nor the install script goes back to an older release, so naming it is how you go back on purpose (the install script accepts `--version` for the same reason). When the service runs a newer copy than the newest release, `update` leaves that copy as it is and says so:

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

   On macOS, everything is in one folder:

   ```sh
   rm -r ~/Library/Application\ Support/tdkd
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

   On Windows, in a PowerShell that you started with "Run as administrator":

   ```powershell
   & "C:\Program Files\tdkd\tdkd-broker.exe" service uninstall
   Remove-Item -Recurse "C:\Program Files\tdkd"
   ```

4. Delete the skill folders that `tdkd skill install` wrote: `.claude/skills/tdkd` or `.agents/skills/tdkd`, in a project or in your home folder.

Deleting a vault does not revoke a key. Revoke keys you no longer need at their providers.
