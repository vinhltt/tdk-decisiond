# Key sources

For each key you choose where the broker gets it. **Keep it in the vault, if nothing speaks against it.** That is the recommended choice, also when you already have a secret manager, because the other two sources put the key outside the broker for a moment at every unlock. [The threat model](threat-model.md#key-sources) says what that means.

| Source | What the vault keeps | Choose it when |
|---|---|---|
| `local-vault`, the default | The key, encrypted | Always, unless the key has to stay in a secret manager |
| `env` | The name of a variable | The key has to stay in a secret manager that can print it or put it into a variable |
| `exec` | Path, checksum and arguments of a program | The broker should fetch the key itself, with a compiled program that prints it |

`env` works on Linux and macOS, `exec` works only on Linux, and neither works in the vault of the [broker service](provision-l2.md). On macOS, `key add` refuses `exec`, because another program of yours could replace the helper between the check and the start. On Windows, `key add` refuses both, because there any program of yours can read what a variable or a helper program holds. Keep the key in the vault instead.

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

2. At each unlock, put the key into the variable for this one command, and name the variable. This example reads the key from the password manager `pass`:

   ```sh
   (SAMPLE_OPENAI_KEY="$(pass show sample/openai)" tdkd-broker unlock --key-env SAMPLE_OPENAI_KEY)
   ```

   Every secret manager with a command that prints the key works in the same way, in Bash and Zsh. The command has to print only the key. When the entry holds more lines, take the first one with `$(pass show sample/openai | head -n 1)`.

   The key is neither in the command line of a program nor in the history of your shell, because both hold only the command that fetches it. Keep the parentheses: without them, Bash still had the key in its memory afterwards.

   **Close the secret manager after the unlock.** While it is open, every program of yours can get the key from it, agents included. GnuPG, for example, remembers the passphrase for a while, and `pass` then printed the key to another program without asking. This makes it forget:

   ```sh
   gpgconf --kill gpg-agent
   ```

   A secret manager that starts a program with the key in a variable works too. The program must still have your terminal, because `unlock` asks for the passphrase there.

3. Check that the client finds the broker:

   ```sh
   tdkd status
   ```

   Some secret managers do not pass `XDG_RUNTIME_DIR` on. That is no problem, because the programs then use the folder of your login session, which is what the variable names on most systems.

   If `tdkd` says that the broker is locked, or does not list the new key, although unlock worked, the variable names another folder in your terminal. Run `env -u XDG_RUNTIME_DIR tdkd status` to find out. If that finds the broker, lock it with `env -u XDG_RUNTIME_DIR tdkd-broker lock`, because a plain `tdkd-broker lock` does not reach it. Then remove the variable from your settings, or keep this key in the vault instead.

Without `--key-env`, unlock stops with exit code 64, and so it does when the secret manager printed no key. The option makes you say each time which variables the broker may read; all others are dropped when it starts. Names that control programs, such as `LD_PRELOAD`, `SSL_CERT_FILE` or `HTTPS_PROXY`, are refused.

The option takes the name of the variable, never the key. `key add` accepts only names in capital letters, digits and underscores there and for `--pass-env`, so that a key pasted by mistake is refused and not stored. Other programs and users of the computer can usually read the command line of a running program, and your shell remembers it. If unlock finds no variable of the given name, it stops with exit code 64 or 65 and does not repeat what you typed. If that was a key, remove it from the history of your shell and replace it at its provider.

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

   [The next section](#give-a-token-to-one-command-only) shows how to set such a variable without leaving it behind.

Rules for a helper:

- Give the absolute path of a compiled program. A script that starts with `#!`, such as `pass`, is refused, and so is a program that other users can change.
- It gets only the variables you name with `--pass-env`. Most helpers need `HOME` to find their settings; `HOME` needs no `--key-env` at unlock.
- It must print only the key, within 30 seconds. It has no terminal, so it cannot ask you anything, and you do not see its error messages. Try the command yourself first.
- **After an update of the helper, unlock refuses it** with exit code 64, because its checksum changed. Run the `key add` command again after an update you made yourself. If you did not update it, find out who changed it.

The checksum covers only the main file of the helper. While the helper runs, your other programs can read its memory.

We ran the example for `pass` with `pass` itself, on Linux. The other examples on this page follow the documentation of the secret managers; there we tested the broker with other programs in their place.

## Give a token to one command only

Do not put `BWS_ACCESS_TOKEN`, `BW_SESSION`, `OP_SERVICE_ACCOUNT_TOKEN` or a similar variable into `~/.bashrc`, `~/.zshrc` or a `.env` file, and do not export it in a terminal where you start an agent. An agent can read it there and fetch every secret that the token opens, without the broker.

Set the variable for a single command instead:

```sh
(read -rs OP_SERVICE_ACCOUNT_TOKEN && export OP_SERVICE_ACCOUNT_TOKEN && tdkd-broker unlock --key-env OP_SERVICE_ACCOUNT_TOKEN)
```

The command waits without a prompt. Paste the token and press Enter; nothing is shown. The token is not part of the command line, so it does not get into the history of your shell. The parentheses matter: the variable disappears with them. This works in Bash and Zsh.

While that command runs, your other programs can still read the token.

## Bitwarden Secrets Manager

This version has no source of its own for Bitwarden; [issue 16](https://github.com/vinhltt/tdk-decisions/issues/16) is about adding one. Use the source `env` together with `bws run`, which starts a program with your secrets in variables named after them:

```sh
(read -rs BWS_ACCESS_TOKEN && export BWS_ACCESS_TOKEN && bws run -- 'tdkd-broker unlock --key-env SAMPLE_OPENAI_KEY')
```

Paste the access token and press Enter, as [the section above](#give-a-token-to-one-command-only) explains. `bws secret get` does not work as a helper on its own, because it prints more than the bare key.

## Change the source of a key

Run `key add` again with the new source. You are asked before the old one is replaced. The budget and the model list stay.

```sh
tdkd-broker key add --profile sample-dev --provider openai --source local-vault
tdkd-broker unlock
```
