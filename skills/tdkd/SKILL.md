---
name: tdkd
description: This skill should be used when the user names tdkd, when a workflow step says to judge with tdkd, or when the user asks a separate decision model, not this session, for a probability, a pick between options or a score, such as "judge this with tdkd" or "get a probability from a decision model". It covers one redacted request, its answer, and a locked broker, a used-up budget or a failed call. Not for ordinary questions such as "which option is best?", and not for managing keys or profiles.
---

# tdkd

`tdkd` asks a decision model for a typed judgment and prints JSON with a probability. There are three kinds: a **noul** (how likely a statement is true), a **choice** (which of several options fits best) and a **score** (where the content falls on an ordered scale). A separate program, `tdkd-broker`, holds the provider keys and adds them to each call. `tdkd` never sees a key, and neither does the agent.

## When to use

- The user names `tdkd`, or a workflow step, such as a judge step, says to use it.
- The user asks for a probability, a pick or a score from a decision model other than the one running this session.

For an ordinary question, answer it yourself. `tdkd` answers one typed question per call and does not write text or code.

## Before the first call

1. Check that the command exists with `command -v tdkd` (`Get-Command tdkd` in PowerShell). When it is missing, tell the user that `tdkd` is not installed and stop. Do not install, download or build it, and do not look for a copy elsewhere.
2. Run `tdkd status`. Exit code 0 does not mean the broker is ready, so read the text. Any other exit code is a real failure: look it up in `references/errors.md`.
   - `broker:` says whether the broker is unlocked.
   - `protection:` and any `warning:` lines below it: pass each warning on to the user once per session.
   - `selected profile:` names the profile this directory uses. When it says `none`, ask the user which profile to use, even when the message lists unlocked ones or suggests `--profile`.
   - `unlocked profiles:` lists each profile with its providers and today's usage against the budget.
   - A `local endpoint:` line names a model on this machine that needs no broker. Use it only when the user asks for it.
   - An `update:` line means a newer version exists. Tell the user; only the user can update.
3. When the broker is locked or the selected profile is not unlocked, go to "When the user has to act".

## Commands the agent runs

| Command | Flags | Use |
|---|---|---|
| `tdkd status` | `--profile` | Broker state, protection level, selected profile, providers |
| `tdkd models` | `--provider`, `--profile` | The models the selected profile may use, as JSON |
| `tdkd decide` | `--request-file`, `--provider`, `--profile` | One request as JSON from standard input or a file; the model goes in the `model` field |
| `tdkd is` | `--question`, `--state-file`, `--model`, `--provider`, `--profile` | Noul |
| `tdkd choose` | `--question`, `--option`, `--state-file`, `--model`, `--provider`, `--profile` | Choice; one `--option` per option |
| `tdkd score` | `--question`, `--option`, `--state-file`, `--model`, `--provider`, `--profile` | Score; one `--option` per level, lowest first |

A flag on a command that does not list it is a usage error (exit code 2). Run `tdkd <command> --help` for the flags of the installed version.

## Commands only the user runs

Every `tdkd-broker` command is for the user, in the user's own terminal. Never run one, not even with `--help`, and never look for a way around the terminal. The ones to name when you need the user to act:

- `tdkd-broker unlock --profile <name>`: load the keys of a profile.
- `tdkd-broker profile bind <directory> <name>`: choose the profile for a directory.
- `tdkd-broker budget set --profile <name> --provider <name> --requests-per-day <count>`: change the daily limits.
- `tdkd-broker update`: install a newer version.

## Ask a question

1. Pick the kind and write one judgment per call. Split a question that joins two with "and" or "or". `references/request-design.md` explains how to phrase the question, the state and the options, and how to run the command.
2. Write the content to judge as a redacted excerpt (see "Redact everything") to a file outside the repository, for example in the scratch folder of the session. Delete the file after the answer.
3. Run the command, with the text in single quotes so that the shell leaves `$` and backticks alone:

   ```bash
   tdkd choose --question 'Which wording of the retry rule fits the code in the excerpt?' \
     --option 'Retry only on timeouts' --option 'Retry on any network error' --state-file /path/to/scratch/excerpt.md
   ```

   Use `tdkd decide` with a request file when a text holds a single quote, or when options need descriptions.
4. Before a series of calls, such as one for each finding of a review, compare their number with what `tdkd status` shows as left of today's budget. When the budget is too small, do not start, because half of the answers may be worth nothing. Treat it as a used-up budget.
5. Tell the user what was sent: the kind, the question, the options, and what the state holds (the excerpt or a summary with its size). Then report the answer.

## Read the answer

The answer is one line of JSON:

- `kind` and `answer`: a noul gives `true` or `false`, a choice gives the name of the chosen option, a score gives the expected level counted from 0, which may fall between two levels.
- `p`: for a noul, the probability that the statement is true, whatever `answer` says, so `false` with `p` 0.05 means the model is 95% sure it is false. For a choice, the probability of the chosen option. For a score, the probability of the most likely level, not of `answer`. A choice or a score can lack it. `probabilities` lists each option or level when the provider reports them.
- `model`, `provider`, `profile` and `usage`: report model and provider with every probability, because probabilities of different models cannot be compared.

A noul with `p` from 0.3 to 0.7 is unsettled: report it so, even though `answer` says `true` or `false`. See "Reading the probability" in `references/request-design.md`.

A `false` or a low score is an answer, not a failure. Do not ask again hoping for another result.

## Provider, profile and model

Use `--provider`, `--profile` or `--model` only when the user asks for it. Never use them to get past a refusal: a profile that is not unlocked, a model that is not allowed or a used-up budget is the user's decision. In the output of `tdkd models`, a provider without `allowed_models` allows any model, and an empty list allows none.

## Redact everything

Everything in the request leaves this machine for a third-party provider: the question, the option names and descriptions, and the state. Send the smallest excerpt that settles the question. Remove secrets, tokens, credentials, personal data and names of customers from all of it, not only from the file. When the content cannot be sent safely, ask the user instead of sending it.

## Never

- Look for a key, in files, variables, process lists or the broker's folders.
- Read a file of the broker, such as its vault, its config or its logs.
- Run a `tdkd-broker` command, or talk to the broker's socket or pipe directly; use only `tdkd`.
- Set a provider's environment variable, or call a provider with another tool.
- Look for a way around the broker, or pass a secret in an argument, a file or a request.
- Ask the user to paste a key, passphrase or recovery key, or accept one in the chat. `tdkd` has no credential variable: when a workflow asks for one, `tdkd status` is the check.
- Choose a profile yourself, whether with `--profile`, by setting `TDKD_PROFILE`, or by editing or repairing `.agents/.tdkd.json`.
- Run `tdkd skill install` unless the user asks, and never add `--force` yourself.

## When the user has to act

**Inside a workflow that has its own way to go on without an answer**, such as a review gate with a fallback, "stop" below means: make no more `tdkd` calls. The workflow goes on and prints its own result unchanged. Do not pause it, and do not wait for the user. After everything it prints, add what the user can do as one line of its own, for example:

> To use `tdkd` in the next run, run `tdkd-broker unlock --profile sample` in your own terminal.

The line asks the user to act and gives no reason for the result, so it also fits a workflow that forbids explaining a missing answer.

Everywhere else:

- **The broker is locked or not running (exit code 20):** stop and ask the user to run `tdkd-broker unlock --profile <name>` in their own terminal, with the profile that `tdkd status` shows as selected, and say why you need it. Name plain `tdkd-broker unlock` only when no profile is selected. When the message says that the broker service is installed, pass on the command it names instead, word for word; never run it yourself.
- **The profile is not unlocked (exit code 21):** stop and ask the user to run `tdkd-broker unlock --profile <name>` in their own terminal. Name the profile exactly as the message does, and say why you need it, for example "the judge step of this review needs the profile sample". Do not ask for any other profile.
- The unlock screen shows what is about to be unlocked, so the user can see what they open. Run `tdkd status` again after the user confirms.
- **The budget is used up (exit code 30):** stop and tell the user. Do not switch profile or provider to carry on.
- **Anything else:** `references/errors.md` gives one action for each exit code.

## Additional resources

- `references/request-design.md`: how to build the state, noul, choice and score requests, name options, pair a choice with a noul, run the command, and read the unsettled zone.
- `references/errors.md`: what to do for each exit code.
