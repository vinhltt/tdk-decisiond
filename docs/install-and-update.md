# Install and update

This page covers installing `tdkd` and `tdkd-broker`, checking a download, updating, and removing everything again.

## Install on Linux and macOS

Run this as your own user. You need `curl` and `openssl`.

```sh
curl -fsSL https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.sh | sh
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
irm https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.ps1 | iex
```

Both programs go into `%LOCALAPPDATA%\tdkd\bin`, and the script adds that folder to your `PATH`. Open a new terminal afterwards.

## Install a fixed version

Add the version when you do not want the newest release, for example to keep several machines the same.

```sh
curl -fsSL https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.sh | sh -s -- --version 1.0.0
```

```powershell
& ([scriptblock]::Create((irm https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.ps1))) -Version 1.0.0
```

## Install for the broker service

The [broker service](provision-l2.md) needs the programs in a folder that only an administrator can change. On Linux and macOS, this installs them into `/usr/local/bin` (Linux) or `/opt/tdkd/bin` (macOS):

```sh
/usr/bin/curl -q -fsSL https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.sh | /usr/bin/sudo /bin/sh -s -- --system
```

Write the whole paths, as above, and run the command from a shell you trust. `sudo` on macOS looks for a program in your own folders first, and any program of yours could stand in for `curl`, `sudo` or `sh`. `-q` keeps `curl` from reading a `.curlrc` of yours, which `sudo` can still find through your `HOME`. The script cannot protect itself from what runs before it starts: your shell, and the `curl` that fetches it. Once it runs with `--system`, it looks for tools only in `/usr/bin`, `/bin`, `/usr/sbin` and `/sbin`.

The script refuses a folder that another account could change, because whoever can replace the broker can take its keys. [What the install script checks](#what-the-install-script-checks) says which folders count.

On macOS, the script also writes `/etc/paths.d/tdkd`, so a new terminal window finds the programs. If you installed them for your own user before, remove that copy: two copies are easy to mix up.

On Windows, `-System` installs into `C:\Program Files\tdkd`, where only administrators can change the programs. Run it in a PowerShell that you started with "Run as administrator":

```powershell
& ([scriptblock]::Create((irm https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.ps1))) -System
```

## What the install script checks

You do not have to do anything for these checks. Nothing is installed when one of them fails.

1. The signature of the checksum list, `SHA256SUMS`, against a public key that is part of the script. No option and no variable changes that key.
2. The SHA-256 checksum of both programs against that list.
3. The version that both programs print, against the version that was asked for. This catches an old release that is served under a new number.
4. Who can change the install folder, for your own folder as well as for `--system`. The script refuses when another account could replace the programs there. The message names the folder and the command that repairs it. `tdkd-broker update` checks the same. See [Who may change the install folder](#who-may-change-the-install-folder).
5. Whether the release is older than the programs that are installed. Without `--version` the script then refuses and names the version to ask for. With `--version` it goes back and says so. A program that others could have changed is not asked for its version and is replaced by any release.

If the script is cut off between replacing the two programs, for example by a power failure, run it again: both programs are then replaced as a pair. A staging folder named `.tdkd-install.*` that an earlier run left in the install folder is removed by the next run once it is an hour old.

If `tdkd-broker update` is cut off in the same way, run it again. On Windows, `tdkd-broker.exe` itself can be missing afterwards, because Windows cannot put a new file in the place of a running program in one step. Then run the install script again, the way you installed the programs. Your vault is not touched.

Some things remain that the script cannot check:

- **What runs before the script.** Your shell and `curl` start first, and the script cannot guard against them. For a system install, run the command from a shell you trust, with the whole paths shown for it above.
- **The script itself** comes from GitHub over HTTPS and is not signed. If you would rather read it first, download it, read it and run the file.
- **An older release.** Whoever controls the answer to "which release is the newest?" can name an older release that was really signed. When programs are installed, the script compares and refuses to go back on its own. A first installation cannot notice it. Compare the version with [the releases page](https://github.com/vinhltt/tdk-decisions/releases), or name the version yourself. `tdkd-broker update` does not go back to an older version on its own either.
- **A mirror.** The variable `TDKD_INSTALL_BASE_URL` makes the script load from another address. A mirror can offer only files that were signed with the same key, but it can offer old ones.

## Who may change the install folder

On Linux and macOS the install script and `tdkd-broker update` judge the folder, every folder above it, and every link on the way. This happens before anything in the folder is started, so a program that somebody else could have replaced never runs, least of all as root. The downloads stay in a staging folder inside the checked folder, not in `TMPDIR`.

| On the way to the programs | Accepted when |
|---|---|
| Owner of a folder or link | It is you or root. With `--system`, only root. |
| A folder that its group may write to | Nobody else is in that group, see below. |
| A folder that everybody may write to | It is above the install folder and has the sticky bit, as `/tmp` has. |
| An access control list | It lets nobody but you and root change the folder. |

**When a group counts as yours:** it is your primary group in `/etc/passwd`, and neither `/etc/passwd` nor `/etc/group` shows anybody else in it. Many distributions give every user such a group. Groups such as `users` and `staff` do not count. Neither does the group of root, unless you are root and alone in it: on Fedora and Alpine, some system accounts have it as their primary group. On macOS no group counts, because those files do not show who is in a group.

A check that cannot be carried out refuses as well, for example when a tool fails or a list cannot be read. Without `getfacl`, the script refuses a folder whose access control list shows as a plus sign in `ls -l`. The `ls` of busybox shows no plus sign, so there it refuses every folder that its group may write to.

To repair a refusal, the owner of the folder or root runs one of these commands:

- `chmod go-w <folder>` takes away what the mode allows others.
- `setfacl -b <folder>` on Linux, or `chmod -N <folder>` on macOS, takes away the access control list.

Then run the install script again, also when it was `tdkd-broker update` that refused. While others could write to the folder, somebody may have changed the programs in it. The script replaces both of them, and it does not start one that others could have changed. Anything else in the folder that you do not know deserves a look as well.

The check believes what the file system reports. It cannot see access lists of the NFSv4 kind, which NFS and ZFS use. It also cannot see who really owns a file where the file system does not keep that, as on FAT, or on an external disk for which macOS ignores ownership. Do not install the programs in such a place when other people use the computer.

On Windows the install script judges the install folder itself. It must belong to you, to the administrators or to the system, must not point to another place, and nobody else may have a right to change it. With `-System`, `Program Files` is judged as well, and your own account does not count as trusted either.

## Check a release by hand

Do this when you want proof that does not depend on the install script. GitHub keeps a signed record of which workflow built each program, and the commands below accept only a program that the release workflow of this repository built from the tag of the version you installed. Replace `v1.0.0` with that version:

```sh
gh attestation verify ~/.local/bin/tdkd-broker --repo vinhltt/tdk-decisions \
  --signer-workflow vinhltt/tdk-decisions/.github/workflows/release.yml --source-ref refs/tags/v1.0.0
gh attestation verify ~/.local/bin/tdkd --repo vinhltt/tdk-decisions \
  --signer-workflow vinhltt/tdk-decisions/.github/workflows/release.yml --source-ref refs/tags/v1.0.0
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

## Install the skill

The skill teaches an agent which `tdkd` commands to run and what to do with each answer and exit code. It describes the commands of one version, so install it in one of these ways only:

- **From the programs**, which gives exactly the skill of the version you installed. `--agent` is `claude`, `codex` or `agents`, and `--global` writes it for all your projects:

  ```sh
  tdkd skill install --agent claude --global
  ```

- **From the marketplace of your agent.** The catalog of this repository names the newest release, so the skill matches the programs of that release:

  ```sh
  claude plugin marketplace add vinhltt/tdk-decisions
  claude plugin install tdkd@tdk-decisions
  ```

  Codex: `codex plugin marketplace add vinhltt/tdk-decisions`, then `codex plugin add tdkd@tdk-decisions`. OMP: `omp plugin marketplace add vinhltt/tdk-decisions`, then `omp plugin install tdkd@tdk-decisions`.

- **With `npx skills add vinhltt/tdk-decisions`**, which takes the skill of the main branch. It can describe commands that your version does not have yet.

When you change the way, delete the copy of the other one first, so that the agent does not read two skills.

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

  When the skill came from the marketplace, update it there instead: `claude plugin marketplace update tdk-decisions`, then `claude plugin update tdkd@tdk-decisions` (`codex plugin marketplace upgrade tdk-decisions` for Codex; `omp plugin marketplace update tdk-decisions`, then `omp plugin upgrade tdkd@tdk-decisions` for OMP).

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

4. Delete the skill folders that `tdkd skill install` wrote: `.claude/skills/tdkd` or `.agents/skills/tdkd`, in a project or in your home folder. A skill from the marketplace goes with `claude plugin uninstall tdkd@tdk-decisions` or `omp plugin uninstall tdkd@tdk-decisions`; in Codex, remove it in `/plugins`.

Deleting a vault does not revoke a key. Revoke keys you no longer need at their providers.
