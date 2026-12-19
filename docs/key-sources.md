# Key sources

For each key you choose where the broker gets it. Use the vault unless you already keep your keys in a secret manager.

| Source | What the vault keeps | Choose it when |
|---|---|---|
| `local-vault`, the default | The key, encrypted | You have no secret manager, or you want the strongest protection |
| `env` | The name of a variable | Your secret manager starts programs with a key in a variable |
| `exec` | Path, checksum and arguments of a program | Your secret manager has a command that prints a key |

`env` and `exec` work only on Linux, and not in the vault of the [broker service](provision-l2.md). <!-- pending: macos --> On Windows, `key add` refuses them, because there any program of yours can read what a variable or a helper program holds. Keep the key in the vault instead.

Whatever you choose, do not export keys in `~/.bashrc`, `~/.zshrc` or another shell profile. Every program you start would get them, agents included, and the broker could not protect anything.

## Keep the key in the vault

```sh
tdkd-broker key add --profile sample-dev --provider openrouter
```

You paste the key once. From then on it exists only in the encrypted vault and, after `unlock`, in the memory of the broker.

## Take the key from an environment variable

1. Store the name of the variable:

   ```sh
   tdkd-broker key add --profile sample-dev --provider openai --source env --key-env SAMPLE_OPENAI_KEY
   ```

2. At each unlock, let your secret manager set the variable for this one program, and name the variable:

   ```sh
   ak secrets run --env SAMPLE_OPENAI_KEY=sample-openai -- tdkd-broker unlock --key-env SAMPLE_OPENAI_KEY
   ```

   This example uses AgentKit, where `sample-openai` is the name of the stored secret. AgentKit asks you to approve the release of the secret to this program first. Another manager that starts a program with a variable works in the same way.

   AgentKit passes only a few variables on, and its help names no option to keep `XDG_RUNTIME_DIR`. On most desktop systems `tdkd` then does not find the broker, so do the next step before you rely on this.

3. Check that the client finds the broker:

   ```sh
   tdkd status
   ```

   If it says that the broker is locked, or does not list the new key, although unlock worked, your secret manager probably did not pass `XDG_RUNTIME_DIR` on. The broker then listens in another folder than the client expects. Run `env -u XDG_RUNTIME_DIR tdkd status` to find out. If that finds the broker, lock it with `env -u XDG_RUNTIME_DIR tdkd-broker lock`, because a plain `tdkd-broker lock` does not reach it. Then use an option of your secret manager that keeps the variable. If it has none, keep this key in the vault instead.

Without `--key-env`, unlock stops with exit code 64. The option makes you say each time which variables the broker may read; all others are dropped when it starts. Names that control programs, such as `LD_PRELOAD`, `SSL_CERT_FILE` or `HTTPS_PROXY`, are refused.

The key is readable for other programs of yours for a moment while the broker starts, and the program that set the variable has it in plain text. [The threat model](threat-model.md#key-sources) has the measurement.

## Take the key from a helper program

1. Store the program and its arguments. Everything after `--` belongs to the helper. This example reads a key with the command line tool of 1Password:

   ```sh
   tdkd-broker key add --profile sample-dev --provider gemini --source exec --pass-env OP_SERVICE_ACCOUNT_TOKEN -- /usr/bin/op read op://sample/gemini/credential
   ```

   You see the path, the checksum, the arguments and the variables, and you have to confirm them.

2. Unlock. The broker runs the helper and takes the key from its output. Name each variable the helper needs:

   ```sh
   tdkd-broker unlock --key-env OP_SERVICE_ACCOUNT_TOKEN
   ```

Rules for a helper:

- Give the absolute path of a compiled program. A script that starts with `#!` is refused, and so is a program that other users can change.
- It gets only the variables you name with `--pass-env`. Most helpers need `HOME` to find their settings; `HOME` needs no `--key-env` at unlock.
- It must print only the key, within 30 seconds. It has no terminal, so it cannot ask you anything, and you do not see its error messages. Try the command yourself first.
- **After an update of the helper, unlock refuses it** with exit code 64, because its checksum changed. Run the `key add` command again after an update you made yourself. If you did not update it, find out who changed it.

The checksum covers only the main file of the helper. While the helper runs, your other programs can read its memory.

The examples on this page follow the documentation of the secret managers. We tested the broker with other programs in their place, not with the secret managers themselves.

## Bitwarden Secrets Manager

This version has no source of its own for Bitwarden. Use the source `env` together with `bws run`, which starts a program with your secrets in variables named after them:

```sh
bws run -- 'tdkd-broker unlock --key-env SAMPLE_OPENAI_KEY'
```

`bws secret get` does not work as a helper on its own, because it prints more than the bare key. <!-- pending: bitwarden issue -->

## Change the source of a key

Run `key add` again with the new source. You are asked before the old one is replaced. The budget and the model list stay.

```sh
tdkd-broker key add --profile sample-dev --provider openai --source local-vault
tdkd-broker unlock
```
