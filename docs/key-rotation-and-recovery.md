# Key rotation and recovery

Find the case that fits. If somebody may have your key, start by revoking it at the provider; everything else can wait.

| What happened | What to do |
|---|---|
| A key should be replaced, or may have leaked | [Replace a key](#replace-a-key) |
| You forgot the passphrase | [Set a new passphrase with the recovery key](#set-a-new-passphrase-with-the-recovery-key) |
| Somebody may know the passphrase | [Change the passphrase](#change-the-passphrase) |
| The computer is lost, or the vault is gone | [Restore a backup](#restore-a-backup) |
| `unlock` says that the vault is older than one this machine has seen | [Accept an older vault](#accept-an-older-vault) |
| You cannot run `tdkd-broker` | [Open the vault with age](#open-the-vault-with-age) |

## Replace a key

1. Create a new key at the provider. If the old one has leaked, revoke it now.
2. Store the new key. You are asked whether to replace the old one. The budget and the model list stay.

   ```sh
   tdkd-broker key add --profile sample-dev --provider openrouter
   ```

3. Unlock again. Until then, the running broker goes on using the old key.

   ```sh
   tdkd-broker unlock
   ```

4. Ask a question to see that the new key works, then revoke the old one at the provider.

   ```sh
   tdkd is --question 'Is 17 a prime number?'
   ```

If you are not sure which key is in the vault, compare it with the one you have. You type the key at a prompt, and only "match" or "do not match" is shown:

```sh
tdkd-broker key list
tdkd-broker key compare openrouter --profile sample-dev
```

To take a key out of the vault without a new one, use `key rm`. The key itself stays valid until you revoke it at the provider.

```sh
tdkd-broker key rm openrouter --profile sample-dev
```

For the vault of the [broker service](provision-l2.md), add `--service` and `sudo` to these commands. On macOS, write the program as `/opt/tdkd/bin/tdkd-broker` after `sudo`. On Windows, [write the whole path](provision-l2.md#change-stop-and-remove-it-on-windows) in a PowerShell with administrator rights instead. You do not have to unlock then.

## Change the passphrase

```sh
tdkd-broker vault change-passphrase
```

The recovery key stays valid. The old passphrase still opens older copies of the vault, such as backups. If somebody may have such a copy, replace the keys too.

If the disk fails in the middle of the change, the command ends with exit code 70 and says which passphrase is in force. When it is the new one, keep it and do not repeat the command because of the error.

## Set a new passphrase with the recovery key

```sh
tdkd-broker recover
```

Type or paste the recovery key, which starts with `AGE-SECRET-KEY-1`. Then choose a new passphrase. Your keys, profiles and limits stay, and so does the recovery key.

If the command is cut off, for example by a power failure, run it again. Until then a passphrase may be refused with a message that `vault.age` and `identity.age` do not belong together, but no key is lost.

Without the passphrase and without the recovery key, nobody can open the vault. Delete it, run `tdkd-broker setup` and enter your keys again.

## Back up the vault

Copy both files together, whenever you changed something:

```sh
cp ~/.local/share/tdkd/vault.age ~/.local/share/tdkd/identity.age /media/sample-backup/
```

They are encrypted, so the copy is as safe as your passphrase and your recovery key. Do not keep the recovery key next to it.

## Restore a backup

If the computer was lost or stolen, revoke the keys at their providers instead, and start with a new vault. A backup is for a damaged or deleted one:

```sh
tdkd-broker lock
cp /media/sample-backup/vault.age /media/sample-backup/identity.age ~/.local/share/tdkd/
tdkd-broker unlock
```

On the same computer, unlock probably refuses the backup with exit code 62, because it is older than the vault you had. The next section explains what to do.

## Accept an older vault

Every change gives the vault a higher number, and the computer remembers the highest one. When the vault has a lower number, somebody put back an older copy. It may contain keys and endpoints that you had removed, so every command refuses it.

**Continue only if you restored the copy yourself.** If you did not, find out who did.

```sh
tdkd-broker vault accept-rollback
tdkd-broker key list
tdkd-broker endpoint list
tdkd-broker model list
```

The first command shows both numbers and asks for a yes. The others show what is in the older vault now. Check budgets as well, because limits you set later are gone. For the service, use `sudo tdkd-broker vault accept-rollback --service`.

The remembered number is a plain text file, so this check finds mistakes and simple attacks, but not a program that runs as you and changes the number too.

## Open the vault with age

The vault consists of standard [age](https://age-encryption.org) files. You can open it without `tdkd`, for example when there is no release for your computer. Use age 1.3 or newer. **The result contains every key in plain text**, so do it in a terminal that nobody watches, and clear the screen afterwards.

With the recovery key, put it into a file that only you can read:

```sh
umask 077
cat > recovery.txt
age --decrypt --identity recovery.txt vault.age
rm recovery.txt
```

After `cat`, paste the recovery key, press Enter and then Ctrl-D.

With the passphrase, open `identity.age` first. It contains the key that opens the vault:

```sh
umask 077
age --decrypt --output identity.txt identity.age
age --decrypt --identity identity.txt vault.age
rm identity.txt
```

The vault of the service has no passphrase and no recovery key, so this works only for your own vault.
