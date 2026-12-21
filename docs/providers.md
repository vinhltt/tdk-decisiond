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

## What leaves your machine

The whole request goes to the provider: the question, the names and descriptions of the options, and the content of the state file. Nothing is removed for you, so take out secrets, personal data and names of customers first.

Who receives it depends on the provider you choose:

- TypeSafe, OpenAI, Google and Cloudflare run the models themselves.
- OpenRouter and Vercel AI Gateway are gateways. They pass your request on to the company that runs the model, so two companies receive it.

Read the terms of your provider on how long requests are kept and whether they are used for training. The broker itself stores no request and no answer. Its [audit log](budget-and-audit.md#the-audit-log) notes only that a call was made.

## When a call fails

- The broker waits up to 60 seconds for an answer.
- After a rate limit (HTTP 429 or 529), `tdkd` waits and tries up to three times more. Each try counts towards the budget. When the provider says that your credit or your quota is used up, `tdkd` does not try again, because only you can change that.
- After HTTP 408 or 409, `tdkd` does not try again by itself. The provider may have worked on the request already and charge it.
- An answer that contradicts itself is refused, for example when the chosen option has a lower probability than another one. Small differences from rounding are accepted.
- When you stop `tdkd` while it waits, a request that was already sent may still count towards the budget and cost money.
- [Exit codes](exit-codes.md) tells the failures apart.
