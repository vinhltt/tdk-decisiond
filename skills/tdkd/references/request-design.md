# Request design

A request is one judgment about some content. Provider-independent, it has a `kind`, a `question`, a `state` and, for a choice or a score, `options`.

## The request JSON of `tdkd decide`

```json
{
  "kind": "choice",
  "question": "Which handling of a missing sample-config.json fits the excerpt?",
  "state": "The loader reads sample-config.json at startup. The excerpt shows no default and no error message.",
  "options": [
    { "name": "Fail at startup with a message", "description": "The program stops and names the missing file" },
    { "name": "Use built-in defaults", "description": "The program starts and uses the defaults of the code" }
  ]
}
```

- Field names use snake case. An unknown field and a field that appears twice are errors, so a mistake is not silently ignored.
- `state` is a JSON string, object or array. It must not be empty, so `{}` and `[]` are refused too. Use an object with named fields when the content has parts, for example `{"claim": "...", "excerpt": "..."}`.
- `model` is an optional field with a model id; `tdkd decide` has no `--model` flag. Leave it out, so that the user's settings decide: `model_order` in the output of `tdkd models`, or without one `default_model`.
- Send it with `tdkd decide` on standard input, or with `--request-file <path>`. The size limit is 10 MiB, far more than a question needs.
- The Clef models of Cloudflare cut off the end of a long state without an error, so `tdkd` refuses a state that might be cut, with exit code 2. The message names the limit in bytes. Shorten the state to what the question needs; do not switch to another model. With a list of models, `tdkd` skips such a model and asks the next one.

The shortcuts build the same request: `tdkd is`, `tdkd choose` and `tdkd score` take `--question`, `--option` and `--state-file`. The file becomes a string state. Without `--state-file`, the question is sent as the state too, because providers refuse a request without content.

## State

- Send only what a person would need to answer quickly: the item and the excerpt it points to, under named fields.
- Each question gets its own state. Questions cannot see each other or each other's answers.
- Leave out what would steer the answer, such as a recommended option, the severity of a finding or a verdict that was already reached.
- Redact the whole request, not only the state: the question and the option names and descriptions leave this machine too. Remove secrets, tokens, personal data and names of customers.

## Noul

A noul rates how likely a statement is true. It takes no options.

- Phrase the question so that a true statement means yes: "The retry rule covers timeouts." Not "Is it wrong that the rule ignores timeouts?".
- The answer is `true` when the probability of yes is at least 0.5.

## Choice

A choice picks one of several options. It takes 2 to 255 options, and the answer is the name of one of them.

- **Name an option by its content.** The name is the answer and is read back by people. "Retry only on timeouts" is a name; "A", "option 2" and "the first one" are not. Letters and positions invite the model to answer by position.
- Put what the option means in its `description`, not in the question.
- Send the options in a neutral order, for example alphabetical by name, so that the first one is not the likely pick.
- A name is unique, has no control characters and no space at either end.
- Leave out an option that stands for "skip" or "none of these"; ask the companion noul instead.

### Companion noul

A choice always names an option, even when none fits. For a decision that matters, ask a second call: a noul such as "At least one of the listed options fits the excerpt." A noul carries no `options` and cannot see the choice, so put the options in its state:

```json
{"excerpt": "...", "options": ["Retry only on timeouts", "Retry on any network error"]}
```

Read the two together: the pick is settled only when the probability of the noul is above 0.7.

## Score

A score places the content on an ordered scale. It takes 2 to 10 levels. Give them from the lowest to the highest in `options`; the first level is 0.

- Name a level by what it looks like in content, such as "Does not mention error handling" and "Handles every error the excerpt shows".
- `answer` is the expected level counted from 0, and it may fall between two levels. `probabilities` is keyed by level number.

## Running the command

- Quote the text of `--question` and `--option` in single quotes. The shell expands `$` and backticks inside double quotes before `tdkd` runs, which can send the value of a variable. When a text holds a single quote, when options need descriptions, and in PowerShell, which has other rules for quotes, write the request to a file and send it with `tdkd decide --request-file <path>`.
- Give a command with one question at least 6 minutes. After a rate limit it tries up to three times more. It waits 1, 2 and 4 seconds, or as long as the provider asks, up to 30 seconds. When the provider asks for more than that, the command does not wait: it fails at once with exit code 40. The broker waits up to 60 seconds for each answer. Nothing is sent later than 270 seconds after the start, also with a list of models. A call you cut off may still use budget.

## Several questions

Send two or more questions with one `tdkd decide-batch`. It keeps to the user's limits and pauses all questions together when the provider limits the rate: for 5, 15, 30 and then 60 seconds, or as long as the provider asks when that is longer. After six pauses in a row without an answer it gives up. Several `tdkd` processes at once cannot do that, so never start them for one series.

Write one request on each line, in a file or on standard input. A line is the request JSON of `tdkd decide` with an `id`:

```json
{"id":"finding-1.holds","kind":"noul","question":"The excerpt has no default for a missing file.","state":"..."}
{"id":"finding-2.holds","kind":"noul","question":"The retry rule covers timeouts.","state":"..."}
```

- An `id` has 1 to 64 letters, digits, dots, underscores or dashes and is unique in the batch. A batch has 1 to 500 questions and at most 10 MiB.
- One model answers the whole batch: name the same `model` in every line, or none. With a list of models, only the first one is asked, and no other one steps in. So the command has no `--no-fallback`.
- When one line is wrong, the message names it, the exit code is 2, and nothing was sent. Fix that line and run the batch once more.
- Use a time limit of 10 minutes. The command sends nothing later than 480 seconds after the start and ends within 540 seconds.
- Write the output to a file in the scratch folder. A line is there as soon as its question is settled, so it is kept when the command is stopped.

Every question gets one line, in any order. Find it by its `id`:

```json
{"id":"finding-2.holds","answer":{"kind":"noul","schema_version":1,"answer":true,"p":0.93,"model":"sample-model-1","provider":"openrouter","profile":"sample-dev"}}
{"id":"finding-1.holds","error":{"exit_code":40,"reason":"rate_limited","message":"..."}}
```

- `answer` is what `tdkd decide` prints.
- `error` means that there is no judgment. It is never a no or a low score.
- Exit code 0 means that every question was answered, and 44 that only some were: use those answers and report the others as missing. Any other code means that there is no answer at all. `references/errors.md` says what to do about each `reason`.

## Before a series of calls

Compare the whole series with what is left today. `tdkd status` prints it for each provider, for example `used today: 12 of 200 requests, 3000 of 500000 input tokens`.

- What is left is the second number minus the first, here 188 requests and 497000 input tokens. A number without `of` has no limit. Check both.
- Count every request: a choice with its companion noul is two. Each new try after a rate limit counts as well, also in a batch, so leave a reserve.
- For the tokens, take one for each byte of all requests together.
- Each provider has its own budget. When `tdkd status` shows a list of models, start when the first provider in it, or one of the others, has room for the whole series. Do not count an entry that is marked as skipped. When only another provider has the room, expect answers of different models, and say so before you start.
- With `--no-fallback` and with `tdkd decide-batch`, only the first provider in the list counts.

## Reading the probability

- A probability from one model is not comparable with one from another model. Providers calibrate differently. Always report `model`, `provider` and `profile` with it, and never apply a threshold that was set for one model to another. An answer with `fallback_from` comes from another model than the first one, so a threshold tuned for the first one does not hold for it.
- **The unsettled zone.** A noul with a probability of yes from 0.3 to 0.7 is not settled; report it as unsettled and not as yes or no. Above 0.7 reads as yes and below 0.3 as no. For a choice, when the top two probabilities differ by less than 0.15, report both options as a low separation. These are starting points; use the thresholds of the workflow that called you when it has its own, and do not fit them again to a handful of cases.
- When `p` is absent, the provider did not report a probability. Say so; do not invent one.
