# Exit codes

Both programs tell you with the exit code what kind of problem there was, and print the details on standard error. A published code never changes its meaning, so scripts can rely on it.

| Code | Name | Program | Meaning | What to do |
|---|---|---|---|---|
| 0 | Success | both | Success | Nothing. An answer of `false` and a low score are successes too, and so is `tdkd status` while the broker is locked. |
| 2 | InvalidUsage | both | Wrong syntax or an invalid request | Read the message. It names the first problem. |
| 20 | BrokerLocked | tdkd | The broker is locked or not running | Run `tdkd-broker unlock` in your terminal. |
| 21 | ProfileNotUnlocked | tdkd | The profile is not unlocked | Unlock the profile the message names. If you did not expect that name, see [which profile is used](profiles.md#which-profile-is-used). |
| 22 | ProfileInvalid | tdkd | The profile does not exist, or .agents/.tdkd.json is invalid | Correct the file the message names, or bind the folder to a profile. |
| 30 | BudgetExhausted | tdkd | The daily budget is used up | Wait for the next UTC day, or raise [the limit](budget-and-audit.md#limit-requests-and-tokens). |
| 31 | NotAllowed | tdkd | The route, model or provider is not allowed | Compare with `tdkd models`. Allow the model, or add the provider to the profile. |
| 40 | UpstreamFailed | tdkd | The upstream failed (5xx, timeout, or still 429 after retries) | Try again in a minute. If the message says `upstream_response_withheld`, do not: the answer repeated your key or could not be searched for it. Check what runs at that address. |
| 41 | UpstreamAuthRejected | tdkd | The upstream rejected the credentials or the account, so the user has to act (401, 402 or 403) | Check the key, the credit and the rights of your account at the provider. |
| 42 | UpstreamRequestRejected | tdkd | The upstream rejected the request itself (any other 4xx); the same request fails again | Read the reason in the message and change the request. |
| 43 | ModelRefused | tdkd | The model refused to answer, so there is no judgment | Do not read this as a no. Ask differently, or decide without the model. |
| 50 | ProtocolMismatch | tdkd | The client and the broker speak different protocol versions | Run `tdkd-broker update`, then unlock again. |
| 60 | NoTerminal | tdkd-broker | No controlling terminal | Run the command yourself in a terminal window. |
| 61 | SignatureInvalid | tdkd-broker | A signature or checksum is invalid | Do not install that file. Try again later, and report it if it stays that way. |
| 62 | VaultRollback | tdkd-broker | The vault was rolled back to an older generation | See [Accept an older vault](key-rotation-and-recovery.md#accept-an-older-vault). |
| 63 | WrongUnlockSecret | tdkd-broker | Wrong passphrase or recovery key | Type it again. If you forgot the passphrase, use `tdkd-broker recover`. |
| 64 | KeySourceRejected | tdkd-broker | A key source was rejected (helper hash mismatch, missing environment variable) | See [Key sources](key-sources.md). |
| 65 | UnsafeEnvironment | tdkd-broker | The environment is unsafe, so the broker refuses to run | Read the message. Usually `--key-env` names a variable that no key may come from. |
| 70 | InternalError | both | Internal error | Read the message. If it does not help, [open an issue](https://github.com/vinhltt/tdk-decisiond/issues) without your question, your settings or any key in it. |

Agents get their own instructions for each code with the skill, which `tdkd skill install` writes.
