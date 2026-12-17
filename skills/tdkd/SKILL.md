---
name: tdkd
description: This skill should be used when the user asks for a typed judgment from a decision model, such as "how likely is it that...", "which of these options fits best", "rate this against a scale", "get a second opinion with a probability", "judge this with tdkd", or when a workflow says to judge with tdkd. It covers running the tdkd client, building a request, reading the answer, and what to do when the broker is locked, a budget is used up or a call fails.
---

# tdkd

`tdkd` asks a decision model for a typed judgment and prints JSON with a probability. There are three kinds: a **noul** (how likely a statement is true), a **choice** (which of several options fits best) and a **score** (where the content falls on an ordered scale). A separate program, `tdkd-broker`, holds the provider keys and adds them to each call. `tdkd` never sees a key, and neither does the agent.

## When to use

- The user asks for a judgment that comes with a probability, from a model other than the one running this session.
- A workflow, such as a judge step, says to use `tdkd`.

Do not use `tdkd` to write text or code. It answers one typed question per call.

## Before the first call

1. Check that the command exists with `command -v tdkd`. When it is missing, tell the user that `tdkd` is not installed and stop. Do not install, download or build it, and do not look for a copy elsewhere.
2. Run `tdkd status`. It exits with 0 even when the broker is locked or the profile is not unlocked, so read its text, not its exit code:
   - `broker:` says whether the broker is unlocked.
   - `protection:` and any `warning:` lines below it: pass every warning on to the user.
   - `selected profile:` names the profile this directory uses, and `unlocked profiles:` lists each profile with its providers and today's usage against the budget.
   - An `update:` line means a newer version exists. Tell the user; only the user can update.
3. When the broker is locked or the selected profile is not unlocked, go to "When the user has to act".

## Commands the agent runs

| Command | Use |
|---|---|
| `tdkd status` | Broker state, protection level, selected profile, providers |
| `tdkd models` | The models the selected profile may use, as JSON |
| `tdkd decide` | One request as JSON from standard input or `--request-file`; full control |
| `tdkd is` | Noul: `--question`, optional `--state-file` |
| `tdkd choose` | Choice: `--question`, one `--option` per option, optional `--state-file` |
| `tdkd score` | Score: `--question`, one `--option` per level from lowest to highest, optional `--state-file` |

`--model`, `--provider` and `--profile` also exist. Run `tdkd <command> --help` for the exact flags of the installed version.

## Commands only the user runs

Every `tdkd-broker` command is for the user, in the user's own terminal. Never run one, not even with `--help`, and never look for a way around the terminal. The ones to name when you need the user to act:

- `tdkd-broker unlock` or `tdkd-broker unlock --profile <name>`: load the keys of a profile.
- `tdkd-broker profile bind`: choose the profile for a directory.
- `tdkd-broker budget set`: change the daily limits.
- `tdkd-broker update`: install a newer version.

## Ask a question

1. Pick the kind and write one judgment per call. Split a question that joins two with "and" or "or". `references/request-design.md` explains how to phrase the question, the state and the options.
2. Put the content to judge in a file, as a redacted excerpt (see below), outside the repository, for example in the scratch folder of the session.
3. Run the command, for example:

   ```bash
   tdkd choose --question "Which wording of the retry rule fits the code in the excerpt?" \
     --option "Retry only on timeouts" --option "Retry on any network error" --state-file excerpt.md
   ```

   Use `tdkd decide` when options need descriptions or the request is built as JSON.
4. Tell the user what was sent: the kind, the question, the options, and what the state holds (the excerpt or a summary with its size). Then report the answer.

## Read the answer

The answer is one line of JSON:

- `kind` and `answer`: a noul gives `true` or `false`, a choice gives the name of the chosen option, a score gives the expected level counted from 0, which may fall between two levels.
- `p`: the probability of that answer. It can be absent. `probabilities` lists each option or level when the provider reports them.
- `model`, `provider`, `profile` and `usage`: report model and provider with every probability, because probabilities of different models cannot be compared.

A `false` or a low score is an answer, not a failure. Do not ask again hoping for another result.

## Provider, profile and model

Use `--provider`, `--profile` or `--model` only when the user asks for it. Never use them to get past a refusal: a profile that is not unlocked, a model that is not allowed or a used-up budget is the user's decision.

## Send only redacted excerpts

The state goes to a third-party provider. Send the smallest excerpt that settles the question. Remove secrets, tokens, credentials, personal data and names of customers before writing the file. When the content cannot be sent safely, ask the user instead of sending it.

## Never

- Look for a key, in files, variables, process lists or the broker's folders.
- Read a file of the broker, such as its vault, its config or its logs.
- Run a `tdkd-broker` command.
- Set a provider's environment variable, or call a provider with another tool.
- Look for a way around the broker, or pass a secret in an argument, a file or a request.
- Edit `.agents/.tdkd.json` to change the profile.

## When the user has to act

- **The broker is locked or not running (exit code 20):** stop and ask the user to run `tdkd-broker unlock` in their own terminal, and say which profile `tdkd status` shows as selected and why you need it.
- **The profile is not unlocked (exit code 21):** stop and ask the user to run `tdkd-broker unlock --profile <name>` in their own terminal. Name the profile exactly as the message does, and say why you need it, for example "the judge step of this review needs the profile sample". Do not ask for any other profile.
- The unlock screen shows what is about to be unlocked, so the user can see what they open. Run `tdkd status` again after the user confirms.
- **The budget is used up (exit code 30):** stop and tell the user. Do not switch profile or provider to carry on.
- **Anything else:** `references/errors.md` gives one action for each exit code.

## Additional resources

- `references/request-design.md`: how to build the state, noul, choice and score requests, name options, pair a choice with a noul, and read the unsettled zone.
- `references/errors.md`: what to do for each exit code.
