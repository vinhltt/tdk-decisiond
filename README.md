# tdk-decisions

Let a coding agent ask a decision model for a judgment without ever giving the agent your API key.

A decision model does not write text. It answers one typed question, such as "is this claim right?" or "which of these options fits best?", and gives a probability with the answer. Two programs take care of the rest:

- `tdkd` is the client. Agents run it, and you can too. It never holds a key.
- `tdkd-broker` is the broker. Only you run it. It keeps your provider keys in an encrypted vault, adds the right key to each request and sends the request to the provider.

Agents can use a key while the broker is unlocked, within the limits you set, but the broker never hands it to them. How far that protection goes depends on how you run the broker, and it has limits you should know. Read [the threat model](docs/threat-model.md) before you store a key that matters.

## What works where

| System | Today |
|---|---|
| Linux x64 and arm64 | Everything in this documentation. |
| macOS x64 and arm64 | Everything, but no helper program can supply a key. A broker that you unlock yourself is [protected less than on Linux](docs/threat-model.md#macos); the [broker service](docs/provision-l2.md) does not have that weakness. |
| Windows x64 | Everything, except that keys come only from the vault. Without the broker service, the protection is [weaker than on Linux](docs/threat-model.md#windows). |

## Install

On Linux and macOS:

```sh
curl -fsSL https://github.com/vinhltt/tdk-decisions/releases/latest/download/install.sh | sh
```

The script checks the signature and the checksums of the release before it installs anything into `~/.local/bin`. [Install and update](docs/install-and-update.md) covers Windows, older versions, checking a download by hand and removing the programs.

## Quick start

Run the `tdkd-broker` commands yourself, in your own terminal. Have your password manager or a pen ready, and a key from one of the [providers](docs/providers.md).

1. Create the vault. Accept the generated passphrase and the recovery key, save both outside this computer, and clear the screen afterwards.

   ```sh
   tdkd-broker setup
   ```

2. Create a profile, which is a named set of keys, and give it a key. You paste the key at a prompt that does not show it.

   ```sh
   tdkd-broker profile add sample-dev
   tdkd-broker key add --profile sample-dev --provider openrouter
   ```

3. Limit what one day can cost. This step is optional.

   ```sh
   tdkd-broker budget set --profile sample-dev --provider openrouter --requests-per-day 200
   ```

4. Unlock. The broker loads the keys and then works in the background for up to 12 hours.

   ```sh
   tdkd-broker unlock
   ```

5. Check the state and ask a question.

   ```sh
   tdkd status
   tdkd is --question 'Is 17 a prime number?'
   ```

   The answer is one line of JSON. Here `p` is the probability that the statement is true:

   ```json
   {"kind":"noul","schema_version":1,"answer":true,"p":0.93,"model":"typesafe/jev-1.16","provider":"openrouter","profile":"sample-dev","usage":{"input_tokens":12,"output_tokens":3}}
   ```

6. Teach your agent how to use `tdkd`. This example writes the skill for Claude Code in all your projects; [Install the skill](docs/install-and-update.md#install-the-skill) has the marketplaces of Claude Code, Codex and OMP.

   ```sh
   tdkd skill install --agent claude --global
   ```

When you are done for the day, wipe the keys from memory:

```sh
tdkd-broker lock
```

## Providers

`tdkd` speaks to TypeSafe, OpenRouter, OpenAI, Gemini (Beta), Vercel AI Gateway and Cloudflare Workers AI, and to [endpoints of your own](docs/custom-endpoints.md). [Providers](docs/providers.md) has their names, default models and what each one receives. Only OpenRouter has been called with a real key so far.

A profile can have a [list of models](docs/profiles.md#give-a-profile-a-list-of-models). When the first one gives no answer, `tdkd` asks the next one and says so in the answer. To ask many questions, [send them as one batch](docs/providers.md#send-many-questions-as-one-batch), which keeps to the rate limits you set.

## Documentation

Start here:

- [Install and update](docs/install-and-update.md)
- [Setup and unlock](docs/setup-and-unlock.md)
- [Threat model](docs/threat-model.md): what is protected, and what is not

Set up keys and limits:

- [Providers](docs/providers.md)
- [Custom endpoints](docs/custom-endpoints.md)
- [Profiles](docs/profiles.md)
- [Key sources](docs/key-sources.md): the vault, an environment variable or a helper program
- [Budget and audit log](docs/budget-and-audit.md)
- [Key rotation and recovery](docs/key-rotation-and-recovery.md)

Go further:

- [The broker as a service](docs/provision-l2.md): keep the keys away from your own programs
- [Use tdkd with tdk-judge](docs/tdk-judge.md)
- [Exit codes](docs/exit-codes.md)

## Build from source

You need a Linux machine, `git` and rootless Podman. The build runs in a container, and the finished programs are static, so they run on any Linux distribution of the same architecture.

```sh
git clone https://github.com/vinhltt/tdk-decisions.git
cd tdk-decisions
eng/ci/publish.sh linux-x64
install -D -m 755 -t ~/.local/bin artifacts/linux-x64/tdkd artifacts/linux-x64/tdkd-broker
```

On an arm64 machine, write `linux-arm64` instead of `linux-x64`.

## License

The code is under the [MIT license](LICENSE).

`tdkd-broker` contains the long word list of the Electronic Frontier Foundation, from [EFF's New Wordlists for Random Passphrases](https://www.eff.org/deeplinks/2016/07/new-wordlists-random-passphrases) by Joseph Bonneau, and uses it to generate passphrases. The list is unchanged and licensed under the [Creative Commons Attribution 4.0 International license](https://creativecommons.org/licenses/by/4.0/).

The programs also contain the .NET runtime, ASP.NET Core (broker only), System.CommandLine and BouncyCastle. The Linux programs contain OpenSSL, musl and the GCC runtime library as well, because they are linked statically. Every release carries the license texts of this software in `THIRD-PARTY-LICENSES.txt`.
