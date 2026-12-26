# Budget and audit log

Agents can use an unlocked profile without asking you. Set limits so that a mistake stays cheap, and read the audit log when you want to know what was called.

## Limit requests and tokens

```sh
tdkd-broker budget set --profile sample-dev --provider openrouter --requests-per-day 200 --input-tokens-per-day 500000
tdkd-broker unlock
```

You can set one limit or both. `none` removes a limit, and `0` refuses every request. Without a budget there is no limit, so also set a spending limit at your provider if it offers one.

Look at today's use with:

```sh
tdkd status
```

When a limit is reached, `tdkd` stops with exit code 30 until the next day begins in UTC. To raise the limit, run `budget set` again and unlock.

With a [list of models](profiles.md#give-a-profile-a-list-of-models), a used-up budget does not stop `tdkd` at once. It goes on with the next provider of the list, which has its own budget. So set a limit for every provider in the list.

How it counts:

- Each profile and provider has its own count.
- A request is counted before it is sent, so a failed one counts too. `tdkd` tries up to three times more after a rate limit, and each try counts. With a list of models, so does each request to another model, at the provider that gets it. In a [batch](providers.md#send-many-questions-as-one-batch), each question counts, and each new try after a rate limit. When the budget is used up in the middle of a batch, the questions that are left are not sent.
- With a token limit, the broker books an estimate before it sends a request: one token for each byte of the request. When the answer says how many input tokens it was, that number replaces the estimate. So requests that are still running already count, and `tdkd status` includes them.
- A request goes out as long as the count is below the limit. The one that reaches the limit is still sent, and the next one is refused.
- The estimate stays when nobody can say what the request cost: after a timeout, after a connection that broke off, when the answer is too large, and when the provider answers without a number of tokens. It is taken back when there was no connection, and when the provider answers with an error and reports no tokens.
- A client that leaves early does not save tokens. The broker reads the answer to its end and counts it. That ends early only when the keys are wiped, for example by `tdkd-broker lock`, and then the estimate stays.
- Tokens count for the day, in UTC, on which the request was sent.
- **After `tdkd-broker lock`, the count starts at zero again.** An unlock while the broker still runs [takes the count over](setup-and-unlock.md#unlock-again-while-the-broker-runs). An agent can lock your broker, but only you can unlock it, so it cannot get a new budget without you.
- The [broker service](provision-l2.md) keeps its count on disk, so a restart does not reset it.

**The token limit is approximate, the request limit is exact.** A token is usually several bytes, so the estimate is mostly too high. With many requests at once, or with a provider that reports no tokens, the limit is therefore reached early. It can also be too low, by what the provider adds to a request itself. Set `--requests-per-day` as well, because that number holds whatever a provider reports. Only an unlock that replaces a running broker [can miss a few of its last requests](setup-and-unlock.md#unlock-again-while-the-broker-runs).

A review with many questions can use a whole budget at once. [Use tdkd with tdk-judge](tdk-judge.md#choose-a-budget) has an example with numbers.

## Limit the models

This section is about the models that are allowed at all, not about the [list of models to ask one after the other](profiles.md#give-a-profile-a-list-of-models). An entry there that is not allowed here is skipped.

Without a list, every model of a provider is allowed. The first model you allow starts a list, and from then on every other model is refused with exit code 31:

```sh
tdkd-broker model allow typesafe/jev-1.16 --profile sample-dev --provider openrouter
tdkd-broker model list
tdkd-broker unlock
```

Write the id exactly as the provider does, in the same case. If the list has exactly one model, that model is used when a question names none.

With a list, the broker also refuses every request that has a field at its top level that `tdkd` does not write, such as a second list with models to fall back to. Another program that talks to the broker gets `model_not_allowed` for it. Without a list, the broker does not look at the fields.

```sh
tdkd-broker model rm typesafe/jev-1.16 --profile sample-dev --provider openrouter
tdkd-broker model allow --any --profile sample-dev --provider openrouter
```

`model rm` takes a model off the list. An empty list refuses every model. `--any` drops the list, so that every model is allowed again.

## The audit log

The broker writes one line of JSON for each call, and one when it starts and stops. Your own broker writes to `~/.local/state/tdkd/audit.log` ([other systems](setup-and-unlock.md#where-the-files-are) use other folders). The service writes to `/var/lib/tdkd/audit.log`, or on macOS to `/Library/Application Support/tdkd/data/audit.log`, which only root can read.

```sh
tail ~/.local/state/tdkd/audit.log
```

```json
{"time":"2026-12-17T15:02:53.4715565+00:00","event":"forward","profile":"sample-dev","binding":"openrouter","method":"POST","path":"/api/v1/decisions","model":"typesafe/jev-1.16","upstream_status":200,"input_tokens":12,"usage":"reported","caller_pid":4711,"caller_cwd":"/home/sample/work/sample"}
```

| Field | Meaning |
|---|---|
| `time` | When it happened, in UTC |
| `event` | `forward` for a call, `started` or `stopped` for the broker |
| `profile`, `binding` | Profile, and the provider or endpoint |
| `method`, `path` | The path as the broker lists it; an account id in it is not shown |
| `model` | The model that the request asked for. Missing when the request names none, when the text cannot be a model id, and when the call ended before the request was read. A model id has up to 200 visible characters, without spaces or accents |
| `upstream_status` | HTTP status of the provider; missing when there was no answer |
| `provider_code` | The provider's own code for its error. Some providers report an error with status 200, so it can stand next to that too. Missing when there is none, when it only repeats the HTTP status, and when the answer was withheld. A code has up to 64 lowercase letters, digits and underscores; anything else is left out |
| `error` | Why the broker refused or ended the call. `client_gone` means that the program that asked went away, and `keys_wiped` that the keys were wiped before there was an answer to pass on, for example by `tdkd-broker lock`. For `stopped`, the reason: `lock`, `expired` after 12 hours, `signal` when the system or a program ended it, or `unreachable` when [its socket was gone](setup-and-unlock.md#when-you-log-out) |
| `input_tokens`, `usage` | Tokens the provider reported; `usage` is `unknown` when it reported none. An estimate is not written here, so the sum of the log can be lower than the count in `tdkd status` |
| `caller_pid`, `caller_cwd` | Process and folder of the program that asked |

The log never contains a question, an answer, the message of an error, a header or an account id. So it tells you that a project asked a model something, but not what.

The broker writes no key into it either. `model` and `provider_code` are the only texts it takes from a request or an answer, and it checks only their form. **If somebody puts a key where a model id belongs, the key is in the log.** Replace such a key at its provider.

Two limits to know:

- At L1 the file belongs to you, so a program that runs as you can change it. The log of the service is out of its reach.
- **The file is not rotated.** It grows with every call. When it gets too large, move it away while the broker is locked:

  ```sh
  tdkd-broker lock
  mv ~/.local/state/tdkd/audit.log ~/audit-sample.log
  tdkd-broker unlock
  ```

If the log cannot be written, for example because the disk is full, the answer that is on its way still arrives, and the broker refuses every call after it. Make room, then unlock again.
