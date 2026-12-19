# The broker as a service (L2)

Run the broker as a system service when you want the operating system to keep your keys away from your own programs, agents included. This level is called L2. The broker you unlock yourself is L1: it runs under your account, and so does an agent. [The threat model](threat-model.md) compares the two.

The service works on Linux with systemd and on macOS. [Windows](#windows) does not have it yet.

**On macOS, write `sudo /opt/tdkd/bin/tdkd-broker` wherever this page says `sudo tdkd-broker`.** There, `sudo` looks for a program in your own folders first, and any program of yours can put a false broker into one of them.

## Before you start

The service protects nothing from an agent that can become administrator without a password. Run this first:

```sh
tdkd status
```

Solve what its `warning:` lines say, or stay with L1 and know its limits:

- On Linux, your account must not be in the group `docker` or `lxd`. Their members can become root without a password.
- `sudo` must ask for a password. Run `sudo -l` and make sure that no rule says `NOPASSWD`. `tdkd status` cannot see such rules, so it stays silent about them.
- In WSL, turn off Windows interop. [The threat model](threat-model.md#wsl) explains why and how.

The first account of a Mac is an administrator, so `tdkd status` reminds you of `sudo` there. That is fine as long as `sudo` asks for your password.

After you typed your password for `sudo`, it stays valid in that terminal for a while. Do not run an agent in the same terminal during that time.

## Install the service

1. Install the programs for the whole system. The service refuses programs in a folder that others could change. On Linux they go into `/usr/local/bin`, on macOS into `/opt/tdkd/bin`. If you built the programs from source, copy both there as root instead.

   <!-- pending: first release -->

   ```sh
   curl -fsSL https://github.com/vinhltt/tdk-decisiond/releases/latest/download/install.sh | sudo sh -s -- --system
   ```

2. Install and start the service. It creates the account `_tdkd`, and only the user who ran `sudo` may use the service.

   ```sh
   sudo tdkd-broker service install
   ```

3. Give it a key. The first use creates the vault of the service. You type the key at a prompt.

   ```sh
   sudo tdkd-broker provision --profile sample-dev --provider openrouter
   ```

4. Choose the profile that `tdkd` uses when nothing else names one. Each user of the service does this once, without `sudo`, because the setting is in their own `config.json`.

   ```sh
   tdkd-broker profile set-default sample-dev
   ```

5. Check the result as your own user. The `protection:` line must say L2, without a warning below it, and `selected profile:` must name your profile.

   ```sh
   tdkd-broker service status
   tdkd status
   ```

There is no passphrase and no `unlock`. The service starts with the computer, unlocks every profile in its vault, and keeps the keys without a time limit.

If a broker of your own is still running, `tdkd` uses the service first. Lock your own one, and remove its keys when you no longer need them there.

## Choose who may use it

Name every user who may use the service. The list replaces the earlier one, so include yourself:

```sh
sudo tdkd-broker service install --user sample-user --user sample-agent
```

The broker checks the account of each caller and closes a connection from any other account before it reads a byte.

## Change its keys and limits

Add `--service` to the commands you know from your own vault, and run them with `sudo`:

```sh
sudo tdkd-broker key list --service
sudo tdkd-broker budget set --profile sample-dev --provider openrouter --requests-per-day 200 --service
sudo tdkd-broker model allow typesafe/jev-1.16 --profile sample-dev --provider openrouter --service
```

Each saved change restarts the service, so it takes effect at once. The daily count survives the restart.

The service takes keys only from its own vault. The sources `env` and `exec` are refused, because nobody is there to set a variable for it.

To use another profile in one of your projects, run `tdkd-broker profile bind . sample-dev` there, without `sudo`. [Profiles](profiles.md) explains the choice.

## Stop, start and remove

`tdkd-broker lock` works only on a broker that you unlocked yourself. It cannot stop the service, because an agent that runs as you could then do the same. Use the service manager of the system.

On Linux, stop it, start it, and read what it printed:

```sh
sudo systemctl stop tdkd-broker
sudo systemctl start tdkd-broker
sudo journalctl --unit tdkd-broker
```

The same on macOS:

```sh
sudo launchctl bootout system/tdkd-broker
sudo launchctl bootstrap system /Library/LaunchDaemons/tdkd-broker.plist
sudo tail -n 20 '/Library/Application Support/tdkd/data/service.log'
```

Both start the service again when the computer starts.

To remove the service, its account and its list of users:

```sh
sudo tdkd-broker service uninstall
```

You are asked whether to delete the vault. Press Enter to keep it; the next `service install` takes it over.

If macOS refuses to delete the account, allow your terminal under System Settings, Privacy & Security, Full Disk Access, and run the command again.

## Where its files are

| What | Linux | macOS, below `/Library` |
|---|---|---|
| Vault, what opens it, budget count and audit log | `/var/lib/tdkd` | `Application Support/tdkd/data` |
| List of allowed users | `/etc/tdkd` | `Application Support/tdkd` |
| Socket | `/run/tdkd/broker.sock` | `Application Support/tdkd/run/broker.sock` |
| What the system knows about the service | `/etc/systemd/system/tdkd-broker.service` | `LaunchDaemons/tdkd-broker.plist` |

## What you should know

- **There is no recovery key.** If the vault of the service is lost, provision the keys again. Keep them where you got them.
- **On Linux, a copy of the whole disk can open the vault** when the machine has no usable TPM 2.0 chip. The service must start without you, so the system keeps what opens the vault. systemd encrypts it with a key of this machine, and without a chip that key is on the same disk. Encrypt the disk if somebody could copy it. We conclude this from how systemd stores the key; we have not tried it, and a real TPM chip has not been tested either.
- **On macOS, and on Linux without systemd credentials**, what opens the vault is a plain file that only the service and an administrator can read. A copy of the disk opens the vault. On a Mac, turn on FileVault.
- **Every profile in the vault is always unlocked.** Put only those keys into it that agents may use at any time, and set a [budget](budget-and-audit.md).
- **Tested on Linux** with Ubuntu 24.04 and systemd 255, on x64 and arm64, with a stand-in for the provider. Other distributions and other versions of systemd have not been tested.
- **Tested on macOS 26**, on x64 and arm64, with a stand-in for the provider. We have not tested whether the service comes back after the computer restarts, nor a Mac where System Integrity Protection is on.

## Windows

<!-- pending: windows -->
On Windows there is no service yet. `service install` and `provision` refuse to run.
