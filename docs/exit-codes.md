# Exit codes

Both programs tell you with the exit code what kind of problem there was, and print the details on standard error. A published code never changes its meaning, so scripts can rely on it. The code of a failed question can come from [a list of models](#with-a-list-of-models).

| Code | Name | Program | Meaning | What to do |
|---|---|---|---|---|
| 0 | Success | both | Success | Nothing. An answer of `false` and a low score are successes too, and so is `tdkd status` while the broker is locked. |
| 2 | InvalidUsage | both | Wrong syntax or an invalid request | Read the message. It names the first problem, for example content that is [too long for the model](providers.md). |
| 20 | BrokerLocked | tdkd | The broker is locked or not running | Run `tdkd-broker unlock` in your terminal. On a machine with the [broker service](provision-l2.md), run the command in the message, which starts the service again; a service without a key does not run, so [provision one](provision-l2.md) first. |
| 21 | ProfileNotUnlocked | tdkd | The profile is not unlocked, or does not exist | Unlock the profile the message names. The [broker service](provision-l2.md) has no unlock: there the profile is missing from its vault, and the message names the command that adds it. If you did not expect that name or misspelled it, see [which profile is used](profiles.md#which-profile-is-used). |
| 22 | ProfileInvalid | tdkd | No valid profile is selected, or config.json or .agents/.tdkd.json is invalid | Correct the file or the name in the message, or [bind the folder to a profile](profiles.md#choose-the-profile-for-a-project). |
| 30 | BudgetExhausted | tdkd | The daily budget is used up | Wait for the next UTC day, or raise [the limit](budget-and-audit.md#limit-requests-and-tokens) for the provider that the message names. |
| 31 | NotAllowed | tdkd | The route, model or provider is not allowed | Compare with `tdkd models`. Allow the model, or add the provider to the profile. |
| 40 | UpstreamFailed | tdkd | The upstream failed or gave no usable answer (5xx, 408, 409, timeout, or still 429 after retries) | Try again in a minute. The same code comes when the broker itself does not answer within three minutes. If the message says `upstream_response_withheld`, do not: the answer repeated your key or could not be searched for it. Check what runs at that address. |
| 41 | UpstreamAuthRejected | tdkd | The upstream rejected the credentials or the account, so the user has to act (401, 402, 403, or 429 for a used-up credit or quota) | Read what the provider answered. Check the key, the credit, the limits and the rights of your account at the provider. A 403 can also be [about the model alone](providers.md#when-a-call-fails). |
| 42 | UpstreamRequestRejected | tdkd | The upstream rejected the request itself (a 4xx that is not listed above); the same request fails again | Read the reason in the message and change the request. If the reason is the model, choose another one. |
| 43 | ModelRefused | tdkd | The model or a content filter refused to answer, so there is no judgment | Do not read this as a no. Do not reword the question to get past the refusal; decide without the model. |
| 44 | BatchIncomplete | tdkd | Only some of the questions of a batch were answered | Use the answers you have. The line of each other question says [why it has none](#with-a-batch). |
| 50 | ProtocolMismatch | tdkd | The client and the broker speak different protocol versions | Run `tdkd-broker update`, then unlock again. For the broker service, run the command in the message; the service starts again by itself. |
| 60 | NoTerminal | tdkd-broker | No controlling terminal | Run the command yourself in a terminal window. |
| 61 | SignatureInvalid | tdkd-broker | A signature or checksum is invalid | Do not install that file. Try again later, and report it if it stays that way. |
| 62 | VaultRollback | tdkd-broker | The vault was rolled back to an older generation | See [Accept an older vault](key-rotation-and-recovery.md#accept-an-older-vault). |
| 63 | WrongUnlockSecret | tdkd-broker | Wrong passphrase or recovery key | Type it again. If you forgot the passphrase, use `tdkd-broker recover`. |
| 64 | KeySourceRejected | tdkd-broker | A key source was rejected (helper hash mismatch, missing environment variable) | See [Key sources](key-sources.md). |
| 65 | UnsafeEnvironment | tdkd-broker | The environment is unsafe, so the broker refuses to run | Read the message. Usually `--key-env` names a variable that no key may come from. |
| 70 | InternalError | both | Internal error | Read the message. If it does not help, [open an issue](https://github.com/vinhltt/tdk-decisions/issues) without your question, your settings or any key in it. |
| 130 | Interrupted | tdkd | Stopped by SIGINT, for example with Ctrl+C | Nothing is wrong. A request that was already sent may still count towards the budget and cost money, so think before you send it again. |
| 143 | Terminated | tdkd | Stopped by SIGTERM, for example by a time limit | As for 130. Give the command more time if a time limit ended it: `tdkd` can wait for several minutes, and a batch takes up to nine. Lines that a batch printed already are complete answers. |

## With a list of models

When a profile has a [list of models](profiles.md#give-a-profile-a-list-of-models), a failure of one model does not end the command as long as [another one may be asked](providers.md#when-a-model-of-the-list-gives-no-answer).

- **A later model answered:** the code is 0. The lines on standard error are about the models before it.
- **No model gave an answer:** the code is that of the first entry. The last line says that no model in the list gave an answer, and the lines above it give the reason for each model. Read all of them before you act, because the code tells only the first.
- **One model stopped the list:** the code and the last message are about that model. This is always so for code 43, and for code 40 when the certificate was not valid or the answer was withheld.

## With a batch

[`tdkd decide-batch`](providers.md#send-many-questions-as-one-batch) prints a line for every question, and the exit code sums them up:

- **Every question was answered:** the code is 0.
- **Some were answered:** the code is 44.
- **None was answered:** the code is that of the first question, in the order of the input, that failed by itself. A question that was not sent because of another one does not count.
- **The input is wrong:** the code is 2, the message names the line, and nothing was sent.

Each line without an answer has the `exit_code` that `tdkd decide` would have ended with, a `reason` and a `message`. These are the reasons:

| `reason` | What happened | Does the batch go on? |
|---|---|---|
| `upstream_failed`, `timeout`, `unreachable` | HTTP 408, 409 or 5xx, no answer in time, or no connection. The question may still cost money, so it is not sent again | Yes |
| `request_rejected` | HTTP 400, 404, 422 or another 4xx | Yes |
| `unusable_answer` | The answer is too large, cannot be read or contradicts itself | Yes |
| `refused` | The model or a content filter refused to answer. This is not a no | Yes |
| `rate_limited` | The provider limits the rate, and waiting did not help or would take too long | No |
| `out_of_time` | The time was up: the question could not be sent, or sent again, within 480 seconds after the start, or had no answer after 540. If it was sent, it may still cost money, and the message says so | No |
| `unauthorized`, `account_limit`, `forbidden` | HTTP 401, 402 or 403, or a code for a used-up credit or quota | No |
| `budget` | Your [daily budget](budget-and-audit.md#limit-requests-and-tokens) for the provider is used up | No |
| `provider_not_available`, `model_not_allowed` | The profile does not have the provider or does not allow the model | No |
| `broker_locked`, `profile_not_unlocked`, `profile_not_found`, `profile_invalid` | You have to unlock, or to correct a setting | No |
| `upstream_tls_failed`, `upstream_response_withheld` | The certificate of the server is not valid, or the broker withheld the answer. Look at it before you ask again | No |
| `broker_unusable`, `protocol_mismatch`, `invalid_request`, `request_too_large`, `internal_error` | Something is wrong with the broker or between the two programs | No |
| `not_sent` | The batch stopped at another question | |

When the batch does not go on, questions that are already running still get their answers. The last line on standard error says how many questions were answered and counts the reasons of the others.

## For agents

Agents get their own instructions for each code with the skill, which `tdkd skill install` writes.
