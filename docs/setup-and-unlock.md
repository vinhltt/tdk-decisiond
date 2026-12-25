# Setup and unlock

Create the vault once. After that, unlock it whenever you want agents to be able to ask, and lock it when you are done.

Run every `tdkd-broker` command yourself, in your own terminal. Without a terminal, all but `lock` and `service status` refuse to run and end with exit code 60. That stops an agent that tries one by mistake. What really keeps a program out is your passphrase, so never give it to an agent.

## Create the vault

Have your password manager or a pen ready, then run:

```sh
tdkd-broker setup
```

1. **Passphrase.** Press Enter to get a generated one: six random words, which is about 77 bits. Save it, then type it back. If you answer `n`, you choose one yourself, and it is refused when it is too easy to guess. Someone who copies the vault can try passphrases for as long as they like, so length is what protects you.
2. **Recovery key.** Press Enter to create one. Save it apart from this computer, for example on paper, and type its last six characters to confirm. It opens the vault when you forget the passphrase. Without it, a forgotten passphrase means that you enter every key again.

Both are shown only once. Clear the screen, and the scrollback of the terminal, when you have saved them.

## Add a profile and a key

A profile is a named set of keys with its own limits. Create one and add a key to it:

```sh
tdkd-broker profile add sample-dev
tdkd-broker key add --profile sample-dev --provider openrouter
```

The key is typed or pasted at a prompt that does not show it. It is never an argument, because arguments end up in the shell history and other programs can read them.

The first profile becomes the default profile, and the first provider of a profile becomes the default provider of that profile. [Profiles](profiles.md) explains how to change both. [Providers](providers.md) lists the names for `--provider`.

## Unlock

```sh
tdkd-broker unlock
```

Type the passphrase. Before any key is loaded, the broker shows what it is about to unlock: each profile, each address a key can be sent to, where the key comes from, and the daily budget. Read it, because agents can edit some of your settings but not what is shown here.

With one profile in the vault, that is all. With several, name those you need, or unlock all of them:

```sh
tdkd-broker unlock --profile sample-dev --profile sample-prod
tdkd-broker unlock --all
```

The command returns, and the broker goes on working in the background. Check it with `tdkd status`, which shows the unlocked profiles, today's usage and how well the keys are protected on this machine.

If unlock stops with exit code 64, a selected profile takes a key from an environment variable or a helper program that did not deliver it. [Key sources](key-sources.md) tells you what to pass.

## Lock

```sh
tdkd-broker lock
```

This wipes the keys from memory and stops the broker. Questions that are still waiting for a provider are ended at once, because each of them carries a key. The provider may have counted them already.

What the command says is what it knows:

| It says | Exit code | What it means |
|---|---|---|
| `Locked: the keys are wiped and the broker has stopped.` | 0 | No request uses a key any more. |
| `No broker answers at <address> any more, but it did not confirm that its keys are wiped.` | 0 | Linux and macOS only. The broker ended while it was being asked, for example because its time was up, and its keys went with it. Or only its socket was removed: then it wipes its keys within 30 seconds. On macOS, a broker that hangs can look the same, as in the next row. |
| `No broker answers at <address>, so nothing was locked.` | 0 | The system says that no program listens at this address. A broker that you unlocked with another `XDG_RUNTIME_DIR` has another address, and this command does not see it. On macOS, a broker that hangs can look the same. When that is possible, the command says so and shows how to end it. |
| `Nothing was locked: …` or `The broker did not stop when asked.` | 70 | Something is at the address, but it does not behave like a working broker. It may be a broker of yours that hangs and still holds its keys. |

In the last case, end the broker yourself. Its keys go with its memory. On Linux and macOS, run `pkill -KILL -u "$USER" -x tdkd-broker`, and on Windows, run `Stop-Process -Force -Name tdkd-broker` in PowerShell.

The broker also locks on its own 12 hours after the unlock. That time is fixed and cannot be changed. `tdkd status` shows when it will happen. The time goes on while the computer sleeps: when it wakes up after that moment, the broker answers no question any more and stops within seconds. Setting the clock back does not give the keys more time, unless that happens in the few seconds in which the computer falls asleep or wakes up. Setting it forward can end them early.

After a restart of the computer the broker is locked too. It never starts on its own, unless you run it [as a service](provision-l2.md).

### When you log out

**Logging out of Linux does not always lock the broker.** Run `tdkd-broker lock` first when the keys should not stay in memory. Without it, your system decides:

- **Programs may go on after a logout.** Then the broker goes on too, until its 12 hours are up. When you log in again, it is still unlocked.
- **The system ends your programs at logout.** Then the broker wipes its keys and stops. systemd does that when `logind.conf` says `KillUserProcesses=yes`. It also ends a broker that runs under your user manager instead of your login, for example after `systemd-run --user --scope tdkd-broker unlock`.

Both were tried over SSH with systemd 255 and 262. A logout from a desktop, from macOS or from Windows has not been tried.

The broker also stops when its socket disappears or is replaced, because nobody could use or lock it any more. It looks when a question arrives, again right before it sends the key, and every few seconds, so it uses no key after that, and the keys and the process are gone within 30 seconds. That happens for example when you unlocked outside of your login session, and the system removes `/run/user/<your user id>` after you have logged out.

## Unlock again while the broker runs

A running broker keeps the keys and limits it was unlocked with. After you change a key, a model list, a budget or an endpoint, unlock once more to use the change.

The new broker replaces the old one:

- If other profiles are unlocked at that moment, you are asked whether to unlock them again too. The answer is yours because another program could pretend to be the old broker and name a profile you did not want to open.
- The requests and tokens counted today are carried over, with the questions that were asked until the old broker stopped. A few of the last ones can be missing when the old broker is of an earlier version, or when its answer gets lost. On Windows a broker of version 1.0.1 or earlier loses it more often, because it closes its pipe before the new broker has read the answer, and a pipe drops what was not read.
- The 12 hours start again.
- If the old broker hangs, it gets no new questions, but it keeps its keys in memory until it goes on. Then it wipes them and stops within seconds. To be sure, end it before you unlock, with the command [above](#lock).
- There is a short gap while the old broker stops. `tdkd` waits for the new one, so agents rarely notice. A question that still waits for a provider when a broker stops, restarts or crashes is ended, and `tdkd` sends it once more when a broker answers again. The provider may have counted the first one already, so you can pay for such a question twice. Both count against the daily budget.

If two `unlock` commands run at the same time, the second one waits until the first one is done, and then replaces its broker. One broker is left, with the profiles of the second command, which tells you when that locks others again.

## Where the files are

| What | Linux | macOS | Windows |
|---|---|---|---|
| Vault: `vault.age`, `identity.age` | `~/.local/share/tdkd` | `~/Library/Application Support/tdkd` | `%LOCALAPPDATA%\tdkd` |
| Settings without secrets: `config.json` | `~/.config/tdkd` | `~/Library/Application Support/tdkd` | `%LOCALAPPDATA%\tdkd` |
| Audit log and highest vault number: `audit.log`, `vault-generation` | `~/.local/state/tdkd` | `~/Library/Application Support/tdkd/state` | `%LOCALAPPDATA%\tdkd\state` |

On Linux, the variables `XDG_DATA_HOME`, `XDG_CONFIG_HOME` and `XDG_STATE_HOME` move these folders. The broker listens on a socket in `$XDG_RUNTIME_DIR/tdkd`. When that variable is not set, both programs use `/run/user/<your user id>/tdkd`, the folder of your login session, if only you can enter it. Without such a folder they use `~/.local/state/tdkd/run`.

If `tdkd status` says that the broker is locked right after you unlocked it, `XDG_RUNTIME_DIR` probably has one value for the broker and another one for `tdkd`. Give both the same value, or remove the variable. `tdkd-broker lock` looks in the same folder as `tdkd`, so it does not reach that broker either.

On macOS the broker listens on a socket in `~/Library/Application Support/tdkd/run`, and the `XDG` variables have no effect. On Windows it listens on a named pipe, which is not a file.

To back up the vault, copy `vault.age` and `identity.age` together. [Key rotation and recovery](key-rotation-and-recovery.md) explains how to restore them.

## On macOS

The commands are the same. One thing differs: no helper program can supply a key, so `key add` refuses the source `exec`. [Key sources](key-sources.md) says why. The protection is weaker than on Linux, as [the threat model](threat-model.md#macos) explains. The [broker service](provision-l2.md) does not have that weakness.

## On Windows

The commands are the same. Three things differ:

- **Keys come only from the vault.** `key add` refuses the sources `env` and `exec`, and `unlock` has no use for `--key-env`.
- **A certificate authority can be missing.** Windows downloads many authorities only when a program first needs them. The broker downloads nothing itself and reads the authorities only when it starts. If `tdkd` reports `upstream_tls_failed`, make Windows download the authority with a request of your own, and unlock again:

  ```powershell
  Invoke-WebRequest -UseBasicParsing https://openrouter.ai
  tdkd-broker unlock
  ```

  What the server answers does not matter. Windows gets the authority while it connects. We have not tried this on a Windows that really lacked the authority. An administrator starts the [broker service](provision-l2.md#windows) again with `Restart-Service tdkd-broker` instead.
- **Another program can hold the name of the pipe.** `unlock` then stops and says so. It cannot take the name away as it can on Linux, so end the other program first.
