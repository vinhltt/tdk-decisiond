# Use tdkd with tdk-judge

`tdk-judge` is a skill of TDK. It lets a review step ask a decision model for a second opinion and shows the answers next to the recommendation, without changing it. With `tdkd` as the judge, the agent needs no API key.

## Set it up

1. Install `tdkd`, create a vault and add a key, as the [quick start](../README.md#quick-start) shows. Install it outside your repositories, as the install script does, because `tdk-judge` never runs a program from inside a repository.

2. Install the skill, so that the agent knows how to call `tdkd`:

   ```sh
   tdkd skill install --agent claude --global
   ```

   Use `--agent codex` for Codex, and `--agent agents` for other agents that read `.agents/skills`. Leave out `--global` to install it only in the current project. You can read it first with `tdkd skill print`.

3. Declare the judge. Add this line to your personal instructions, for example to `~/.claude/CLAUDE.md`:

   ```text
   Judge: use `tdkd`.
   ```

   In a file that is committed to the repository, the same line allows the judge only when somebody asks for it, for example with `--judge`. You can also write the line into the conversation, which is enough for that session.

4. Choose a budget, as the next section explains, and unlock:

   ```sh
   tdkd-broker unlock --profile sample-dev
   ```

`tdkd` has no variable for a credential. When a setup guide tells you to check whether a key is set, use `tdkd status` instead.

## Choose a budget

One question is one request, and a review asks many. A red-team review asks three questions about each finding: whether the evidence holds, whether it matters, and what to do about it. In our test, 6 findings took 18 requests. A full review with 27 to 37 findings therefore needs 81 to 111.

A missing answer does not void the consultation when `tdk-judge` asks with [`tdkd decide-batch`](providers.md#send-many-questions-as-one-batch): it shows the answers it got, says how many of how many there are, and marks the others as missing. A missing answer is never counted as a no. An older `tdk-judge`, which asks one question at a time, treats the whole consultation as unavailable when one answer is missing.

Half a consultation is still worth less than a whole one, so the skill tells the agent to compare the number of questions with what is left of today's budget, and not to start when it is too small. So set the limit for whole reviews: 111 for each one you expect in a day, and some more for other questions. This is enough for three:

```sh
tdkd-broker budget set --profile sample-dev --provider openrouter --requests-per-day 400
tdkd-broker unlock --profile sample-dev
```

`tdkd status` shows how much of it is used today.

## Choose how fast it asks

A review sends its questions as one batch. Without a setting, that asks 2 questions at a time and waits out a rate limit by itself, which is right for most accounts. If reviews still come back with answers missing because of a rate limit, tell `tdkd` the limit of your provider, for example 20 requests per minute:

```sh
tdkd-broker rate-limit set --provider openrouter --requests-per-minute 20
```

A batch ends after nine minutes at the latest, so about 160 questions fit in it at that rate. [Limit how fast a batch asks](providers.md#limit-how-fast-a-batch-asks) has the other settings.

## Keep the judge to one model

If the profile has a [list of models](profiles.md#give-a-profile-a-list-of-models), another model can answer when the first one does not. Probabilities of different models cannot be compared, so the skill tells the agent to ask only the first model of the list for `tdk-judge`. An agent without the skill does not know that. To be sure, say it in the line that declares the judge:

```text
Judge: use `tdkd` with `--no-fallback`.
```

You can also name the model yourself, for example with `--provider openrouter` and `--model typesafe/jev-1.16`. If that model gives no answer, the review goes on without the judge. A batch never asks another model than the first one, so `tdkd decide-batch` needs no such option and does not have it.

## Check that it works

Ask for a judgment directly in your agent:

```text
/tdk-judge 17 is a prime number
```

You should see a table under the heading "Judge", and a line below it that names `tdkd` as the transport. If the judge is reported as unavailable, run `/tdk-judge setup`. It lists what is missing.

Then use it in a review:

```text
/tdk-plan sample-001 --red-team --judge
```

## When the broker is locked

The review goes on without the judge and uses its own fallback. At the end, the agent asks you in one line to unlock the profile. Unlock it, and the next review uses the judge again. The agent cannot unlock it for you.

## What was tested

We ran red-team reviews with TDK 1.146.0, Claude Code and OpenRouter, with the line above written into the conversation and with `--judge`. The agent accepted `tdkd` as the judge in every run. The run with an unlocked broker showed the complete table. The runs with a locked broker went on with the fallback and asked for the unlock at the end. In one run, the limit on requests was reached in the middle: the review used its fallback, made up no answers, and asked for a higher limit at the end.

We also sent a batch of 39 short questions to a free model of OpenRouter, without a review. All of them were answered, in 14 seconds with 2 questions at a time and in 5 seconds with 6. The provider limited no request in either run.

Not tested: a review that uses a batch, a batch that meets the rate limit of a real provider, a profile with a list of models, a review with more than 6 findings, the other review steps of TDK, `/tdk-judge` on its own, the line in your personal instructions and the judge without `--judge`, the skill installed with `--global`, and a limit on tokens that runs out in the middle.
