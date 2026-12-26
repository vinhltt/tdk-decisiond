# Providers

Add a key for a provider with its name from this table, for example `--provider openrouter`:

```sh
tdkd-broker key add --profile sample-dev --provider openrouter
tdkd-broker unlock
```

| Name | Service | The key is sent only to | Default model |
|---|---|---|---|
| `typesafe` | TypeSafe | `https://api.typesafe.ai` | `jev-1.16.0` |
| `openrouter` | OpenRouter | `https://openrouter.ai` | `typesafe/jev-1.16` |
| `openai` | OpenAI | `https://api.openai.com` | `gpt-6-luna` |
| `gemini` | Google Gemini, Beta | `https://generativelanguage.googleapis.com` | `gemini-decision-2` |
| `vercel-ai-gateway` | Vercel AI Gateway | `https://ai-gateway.vercel.sh` | `typesafe-ai/jev-1.16.0` |
| `cloudflare` | Cloudflare Workers AI | `https://api.cloudflare.com` | `@cf/cloudflare/clef-2` |

**Only OpenRouter has been called with a real key**, on Linux and macOS, each with x64 and arm64, and on Windows x64. The other five follow the documentation of their providers and are tested against a stand-in. If one of them does not work for you, please [open an issue](https://github.com/vinhltt/tdk-decisions/issues).

Three providers have something special:

- **Gemini:** Google calls this interface Beta, so it can change without notice.
- **Cloudflare:** the address contains your account id. The command asks for it, or you pass it with `--account-id`. It is stored in the vault. Only the model in the table works. Cloudflare documents that it reads 65,536 tokens, the question and the options included, and cuts off the end of longer content without telling you. `tdkd` refuses a request that might be cut before it is sent, with exit code 2. It counts one token for each byte, because the real number is never higher. So about 64,000 letters of English pass, although the model could read more.
- **OpenRouter:** the `cloudflare/clef` models cut long content in the same way, so `tdkd` checks them too. OpenRouter reports that `cloudflare/clef` and `cloudflare/clef-flash` read only about the first 2,000 tokens. They get at most 1,800 bytes of content.

## Choose a provider for a question

The first provider you add to a profile becomes its default. Change the default, or name a provider for one question:

```sh
tdkd-broker profile set-provider sample-dev openai
tdkd is --question 'Is 17 a prime number?' --provider openrouter
```

`tdkd-broker` commands that change a profile take effect after the next `tdkd-broker unlock`.

## Choose a model

See which models the selected profile may use:

```sh
tdkd models
```

Without `--model`, `tdkd` uses the default model of the table. If the profile allows exactly one model, that one is used. [Budget and audit log](budget-and-audit.md#limit-the-models) explains how to allow models.

To use another model without naming it each time, or to name models that step in for it, [give the profile a list of models](profiles.md#give-a-profile-a-list-of-models). The default provider then counts only for a question that names a model but no provider.

## Ask a question

There are three kinds of questions. All of them print one line of JSON.

How likely is a statement true?

```sh
tdkd is --question 'The function returns true for prime numbers.' --state-file excerpt.md
```

Which option fits best?

```sh
tdkd choose --question 'Which rule fits the code?' --option 'Retry only on timeouts' --option 'Retry on any network error' --state-file excerpt.md
```

Where does the content fall on a scale? Give the levels from the lowest to the highest:

```sh
tdkd score --question 'How complete is the error handling?' --option 'None' --option 'Some errors' --option 'Every error' --state-file excerpt.md
```

The file holds the content the question is about. Without `--state-file`, the question is judged on its own.

For options with descriptions or for structured content, write the request as JSON and send it with `tdkd decide`:

```sh
tdkd decide --request-file request.json
```

```json
{
  "kind": "choice",
  "question": "Which rule fits the code?",
  "state": "The client waits 30 seconds and then sends the request again.",
  "options": [
    { "name": "Retry only on timeouts", "description": "Other failures are reported at once" },
    { "name": "Retry on any network error" }
  ]
}
```

## Read the probability

`p` is the probability the model gives its answer. For `tdkd is`, it is always the probability that the statement is true, also when the answer is `false`.

Never compare probabilities of different models or providers. Each model is calibrated in its own way, so 0.8 from one does not mean the same as 0.8 from another, and a threshold you found for one model does not fit the next. Keep the fields `model` and `provider` of the answer next to every probability you write down.

## When a model of the list gives no answer

This section is about a profile with a [list of models](profiles.md#give-a-profile-a-list-of-models). What went wrong with one model decides what `tdkd` does next:

| What happened | What `tdkd` does | `reason` |
|---|---|---|
| HTTP 403 | Asks the next model | `forbidden` |
| HTTP 429 or 529, [after the last try](#when-a-call-fails) | Asks the next model | `rate_limited`, `overloaded` |
| HTTP 408, 409 or 5xx, no answer in time, or no connection | Asks the next model. The failed request may still cost money | `upstream_failed`, `timeout`, `unreachable` |
| HTTP 400, 404, 422 or another 4xx | Asks the next model | `request_rejected` |
| An answer that is too large, cannot be read or contradicts itself | Asks the next model | `unusable_answer` |
| HTTP 401 or 402, or a code for a used-up credit or quota with any status | Leaves this provider out and asks the next one | `unauthorized`, `account_limit` |
| Your [daily budget](budget-and-audit.md#limit-requests-and-tokens) for the provider is used up | Leaves this provider out and asks the next one | `budget` |
| The profile does not have the provider or does not allow the model, the content is too long for the model, the list had the same model before, or the provider was left out | Skips the entry without a request | `provider_not_available`, `model_not_allowed`, `state_too_long`, `duplicate`, `same_provider` |
| The model or a content filter refused to answer, the certificate of the server is not valid, or the broker withheld the answer | Stops, so that you see it | |
| The broker is locked or fails, or the request itself is not valid | Stops, because every other model would fail too | |

For each model that gave no answer, `tdkd` prints a line on standard error. When a later model answers, the exit code is 0, and the answer says in `fallback_from` which models came before it:

```json
{"kind":"noul","schema_version":1,"answer":true,"p":0.99,"model":"microsoft/microsoft-decision-1.1","provider":"openrouter","profile":"sample-dev","fallback_from":[{"provider":"openrouter","model":"typesafe/jev-1.16","reason":"forbidden","status":403,"provider_code":"permission_denied"}]}
```

- `provider` and `model` say what was asked. `model` is missing when the entry names none and the profile does not have the provider.
- `reason` is one of the words in the table.
- `status` is the HTTP status, and `provider_code` the provider's own code for the error. Each is there only when the provider sent one.

**A threshold for the first model does not fit the one that stepped in**, as [Read the probability](#read-the-probability) explains. Look for `fallback_from` before you compare `p` with a number.

When no model gave an answer, the [exit code](exit-codes.md#with-a-list-of-models) is that of the first entry.

To get an answer from one model only:

- `--no-fallback` asks the first entry and no other one.
- `--provider`, `--model` or the field `model` in the request replaces the list for this question.

## What leaves your machine

The whole request goes to the provider: the question, the names and descriptions of the options, and the content of the state file. Nothing is removed for you, so take out secrets, personal data and names of customers first.

Who receives it depends on the provider you choose:

- TypeSafe, OpenAI, Google and Cloudflare run the models themselves.
- OpenRouter and Vercel AI Gateway are gateways. They pass your request on to the company that runs the model, so two companies receive it.
- With a [list of models](profiles.md#give-a-profile-a-list-of-models), the same request can go to every provider in the list, one after the other. Name only providers that may see your content.

Read the terms of your provider on how long requests are kept and whether they are used for training. The broker itself stores no request and no answer. Its [audit log](budget-and-audit.md#the-audit-log) notes only that a call was made and for which model.

## When a call fails

- The broker waits up to 60 seconds for an answer.
- After a rate limit (HTTP 429 or 529), `tdkd` waits and tries up to three times more, unless the provider asks for a pause of more than 30 seconds. Each try counts towards the budget. When the provider says that your credit or your quota is used up, `tdkd` does not try again, because only you can change that.
- After HTTP 408 or 409, `tdkd` does not try again by itself. The provider may have worked on the request already and charge it.
- `tdkd` sends no request later than 270 seconds after it started, whether it is another try or the next model of a list.
- An error is shown as the provider sent it, in one line and up to 2000 characters. Some providers quote a part of your key in it. That part then appears in your terminal, and in the transcript of an agent that ran the command. The broker [withholds an answer with the whole key](threat-model.md#what-the-broker-does-at-both-levels).
- HTTP 403 can be about the key or only about the model. For example, your account at a gateway may not be allowed to use the models of one company, while other models work with the same key.
- TypeSafe and Cloudflare document no error code for a refusal. If one of them rejects a request because of its content, `tdkd` cannot tell that from any other rejected request, and with a list it asks the next model.
- An answer that contradicts itself is refused, for example when the chosen option has a lower probability than another one. Small differences from rounding are accepted.
- When you stop `tdkd` while it waits, a request that was already sent may still count towards the budget and cost money.
- [Exit codes](exit-codes.md) tells the failures apart.
