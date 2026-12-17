# Exit codes

`tdkd` prints an error as one line that starts with `tdkd:` on standard error. The exit code says what to do. An exit code is never reused for another meaning.

| Code | Name | Action |
|---|---|---|
| 0 | Success | Read the JSON on standard output. A noul that answers `false` and a low score are answers. `tdkd status` also exits with 0 when the broker is locked, so read its text. |
| 2 | InvalidUsage | The syntax or the request is wrong. The message names the first problem, such as an unknown field, an empty state or the wrong number of options. Fix the request and run it once more; do not loop. |
| 20 | BrokerLocked | The broker is locked or not running. Stop and ask the user to run `tdkd-broker unlock` in their own terminal. Run `tdkd status` after the user confirms. |
| 21 | ProfileNotUnlocked | The selected profile is not unlocked. Stop, name the profile and the reason, and ask the user to run `tdkd-broker unlock --profile <name>` in their own terminal. Do not use another profile instead. |
| 22 | ProfileInvalid | The profile does not exist, no profile is selected for this directory, or `.agents/.tdkd.json` is invalid. Tell the user what the message says and ask which profile to use or to run `tdkd-broker profile bind`. Pass `--profile` only with a name the user gave. |
| 30 | BudgetExhausted | The daily budget of the profile and provider is used up. Stop and tell the user. Only the user can raise the limit with `tdkd-broker budget set`. Do not switch profile or provider to carry on. |
| 31 | NotAllowed | The route, the model or the provider is not allowed for this profile. Tell the user what the message names. Do not try other models or providers to find one that passes. |
| 40 | UpstreamFailed | The upstream failed: a 5xx, a timeout, or a rate limit that lasted after the retries. Wait and try once more later; when it fails again, tell the user. **Exception:** when the message contains `upstream_response_withheld`, the answer was held back because it contained the key. Do not retry, do not look for the content, and tell the user. |
| 41 | UpstreamAuthRejected | The upstream rejected the key or the account: a 401, a 402 (no credit or a spending limit) or a 403. Do not retry. Tell the user, who has to check the key or the account. |
| 42 | UpstreamRequestRejected | The upstream rejected the request itself, with a 4xx other than those above, and the same request fails again. Read the reason in the message, change the request once (for example a smaller state or a valid model id), or tell the user. |
| 43 | ModelRefused | The model refused to answer, so there is no judgment. This is not a no and not a low score; do not record it as one. Do not send the same request again. Tell the user, or rephrase once when the content may be the cause. |
| 50 | ProtocolMismatch | `tdkd` and the broker run different versions. Ask the user to install both in the same version, with `tdkd-broker update`, and to unlock again in their own terminal. |
| 60 | NoTerminal | Only `tdkd-broker` returns this code. The agent never runs the broker. When the user reports it, they have to run the command in a real terminal. |
| 61 | SignatureInvalid | Only `tdkd-broker` returns this code, for a signature or checksum that is invalid. Tell the user not to install that file. |
| 62 | VaultRollback | Only `tdkd-broker` returns this code, when the vault went back to an older generation. This is for the user to resolve. |
| 63 | WrongUnlockSecret | Only `tdkd-broker` returns this code, for a wrong passphrase or recovery key. This is for the user to resolve. |
| 64 | KeySourceRejected | Only `tdkd-broker` returns this code, when a key source was rejected. This is for the user to resolve. |
| 65 | UnsafeEnvironment | Only `tdkd-broker` returns this code, when the environment is unsafe and the broker refuses to run. This is for the user to resolve. |
| 70 | InternalError | An internal error. Tell the user the message and the command, without the content of the state. Do not loop. |

The codes 60 to 65 are listed so that an agent can read a message that the user pastes. Never run a `tdkd-broker` command to find out more.
