# Threat model

`tdkd` exists so that an agent can use your provider key without being able to copy it. This page says how far that goes on each system, what you have to do for it, and where it ends.

The short version:

- While the broker is unlocked, any program that runs as you can **use** your keys through it, within your limits. Nothing here prevents that.
- What the broker prevents is that such a program **gets** the key.
- Against an agent that makes mistakes or follows a planted instruction, the broker you unlock yourself (L1) is a solid improvement over a key in a file. Against a program that attacks the broker on purpose, only the service (L2) is a boundary, and only under [its conditions](#when-l2-holds).

## The three levels

| Level | Where the key is | What a program that runs as you can do |
|---|---|---|
| L0, without `tdkd` | In an environment variable, a `.env` file or a shell profile | Read it and send it anywhere |
| L1, `tdkd-broker unlock` | In the memory of a broker under your account | Use it while it is unlocked. Reading it takes an attack on your account, such as replacing the broker program |
| L2, the broker service | In the memory of a broker under its own account | Use it. The system refuses everything else, as long as the program cannot become administrator |

`tdkd status` prints the level that is active, with a warning for everything it finds that weakens it. The client takes the level from the account that owns the other end of the socket, not from what the broker claims.

## What each system gives you today

| System | L1 | L2 |
|---|---|---|
| Linux | Works | Works with systemd |
| WSL 2 | Stops only accidental leaks while Windows interop is on | Not supported while Windows interop is on |
| macOS | Works, [with more ways around it](#macos) | Works |
| Windows | Works, [with more ways around it](#windows) | Works, and is a boundary [only for a standard account](#the-service-on-windows) |

Everything below describes Linux, and the sections about [macOS](#macos) and [Windows](#windows) say what is different there.

## What the broker does at both levels

- **A key goes only to its own address.** The vault ties each key to one origin, and only the paths for decisions and model lists are open. A client cannot name another host, method or path.
- **The key is in no output.** The broker writes it into no message, log, argument or file outside the encrypted vault. Lists show only a hint: the public start of the key and its last four characters, and nothing of a short key.
- **An answer that repeats the key is withheld.** The broker searches each answer for the key before it passes the answer on, also in the escaped form JSON allows, whether the answer is valid JSON or not, and in JSON inside a JSON text. An answer it cannot search, because it is compressed, not plain text or escaped more than 32 times over, is withheld too.
- **Variables do not steer it.** Settings for preloaded libraries, proxies, certificates and the .NET runtime have no effect on the broker, because it drops every variable it does not need before anything else runs. The Linux programs are static, so there is no loader that would load a library into them.
- **It follows no redirect and uses no proxy**, and it downloads no certificate that a server left out.
- **It asks you.** Unlocking, adding a key and changing a limit need your passphrase, typed in a terminal. There is no option and no variable for it. Without a terminal these commands refuse to run, which stops an agent that tries them by mistake. A program can create a terminal for itself, but it still does not know the passphrase. Any program of yours can lock the broker.
- **Limits are enforced in the broker**, not in the client: the [daily budget and the allowed models](budget-and-audit.md).
- **The client checks whom it talks to.** It sends a request only to a broker that runs under your account or under the account of the service.

## What L1 stops, and what it does not

Another program under your account cannot read the memory of the broker, attach a debugger to it, read its environment or make it write a crash dump with the keys. This is tested on Linux x64 and arm64, each time next to a broker without the protection, where the same attempts find the key.

A program under your account that wants your key still has ways, and L1 does not close them:

- **Replace the program.** `~/.local/bin/tdkd-broker` belongs to you, and so do your shell profile and its aliases. A false broker that you start yourself gets your passphrase.
- **Watch you type.** Whatever can read your terminal or your keyboard sees the passphrase.
- **Wait for a key from a variable or a helper.** Such a key exists outside the broker for a moment; see [key sources](#key-sources).
- **Change files that are yours.** It can edit `config.json`, delete or change the audit log, or put back an older vault.

We have not tried these attacks; they follow from how accounts work. If they matter to you, use L2 and keep agents away from administrator rights.

## When L2 holds

The service runs under its own account, so the system refuses your programs access to its memory, files and process. This holds only if a program that runs as you cannot become root:

- **No `docker` and no `lxd` group.** Their members can start a container that has the whole disk of the machine.
- **`sudo` asks for a password.** With a `NOPASSWD` rule, every program of yours can be root. `tdkd status` warns when your account is in a group that usually may use `sudo`. It cannot read the rules, so it sees neither a rule for your account alone nor whether a password is asked for. Run `sudo -l` to see them. After you typed your password, do not run an agent in that terminal until `sudo` would ask again.
- **In WSL, interop is off**, as the next section explains.

Root can read the memory of every process. No level protects a key from root.

What opens the vault of the service is stored on the machine, because the service starts without you. Without a usable TPM 2.0 chip, a copy of the whole disk is enough to open it. [The broker as a service](provision-l2.md#what-you-should-know) has the details.

## WSL

In WSL, `wsl.exe -u root` gives any of your programs root without a password as long as Windows interop is on, and it is on by default. Turn it off if you want L2. Write this into `/etc/wsl.conf` as root:

```text
[interop]
enabled=false
```

Then run `wsl.exe --shutdown` in Windows and start the distribution again. You can then no longer start Windows programs from inside WSL.

We tried this with one version of WSL 2: with interop on, a user without any rights became root, and with interop off, the same attempt was refused. `tdkd status` goes on showing its warning about interop after you turned it off, because WSL still reports it as on. L2 inside WSL has not been tested.

## macOS

Another program under your account cannot attach a debugger to the broker, find a key in its environment, or make it write a crash dump. Variables such as `DYLD_INSERT_LIBRARIES` load no library into `tdkd-broker` or `tdkd`, because the signature of the programs forbids it. This is tested with the published programs on macOS 26, on x64 and arm64, each time next to a program without the protection, where the same attempts succeed.

That is still no boundary against a program that targets the broker, and `tdkd status` always says so. All the ways that L1 leaves open on Linux are open here too, and this one comes on top:

- **A program that may debug others can read the memory.** Any program can sign itself as a debugger. Where macOS lets your account debug other programs, such a program reads the keys out of the running broker, and nothing in the broker can refuse it. We tested this on machines where System Integrity Protection is off.

We have not tested a Mac where System Integrity Protection is on, which is how Macs are delivered. It may stop that program, but do not rely on it.

The service (L2) is the boundary that L1 is not. It runs under the account `_tdkd`, and macOS refused every attempt of another account to read its memory, variables and files or to switch it off. This is tested with System Integrity Protection off and with every program allowed to debug, which is the best case for an attacker. Root succeeded each time, so [the same conditions](#when-l2-holds) hold as on Linux, with these differences:

- **The programs are in `/opt/tdkd/bin`**, where only root can change them, because `/usr/local/bin` often belongs to the user who installed Homebrew. Commands for the service refuse to run from a place that other users can change. Call them with the whole path after `sudo`, because `sudo` looks through your own folders on macOS. A false broker in one of them would not refuse anything.
- **What opens the vault is a plain file** that only the service and root can read. Turn on FileVault if somebody could copy the disk.
- **Access lists count before the mode of a file.** On macOS, a folder can pass on a right to everything that is created in it, and a file is then open to others although its mode says that it is closed. `service install` takes such entries away from its own folders. It refuses to install below a folder that others can change. If somebody opens the folder of the vault later, `tdkd-broker service status` warns, and no command puts another key into it.
- **Every user of the machine can restart or freeze the service**, also one who is not on its list. macOS allows that for every system service, with `launchctl kickstart`, and no setting of the service prevents it. Requests that are running break off, and a frozen service answers nobody until it is started again. The user cannot read a key that way and gets no used budget back, because the service writes a request down before it sends it. Nobody else can take the place of the service meanwhile: only root and the service itself can write to the folder of its socket. `tdkd` waits a few seconds at most, says that the service does not answer, and names the command that starts it again: `sudo /opt/tdkd/bin/tdkd-broker service install`.

## Windows

Another program under your account cannot open the memory of the unlocked broker, its threads or its access token, and cannot write a dump of it. A library that lies next to `tdkd-broker.exe` or `tdkd.exe` is not loaded. This is tested with the published programs on Windows Server 2025, each time next to a broker without the protection, where the same attempts succeed.

That is still no boundary against a program that targets the broker, and `tdkd status` always says so. All the ways that L1 leaves open on Linux are open here too, and these come on top:

- **It can listen together with the broker.** Windows sees no difference between the broker and another program under your account, so that program can add itself to the pipe of the broker. It then gets some of the questions and can invent answers. It does not get a key. We tested this.
- **It can attack the start.** For a moment, `unlock` runs in an ordinary process that starts the protected one. Whoever controls that process can start something else in its place. We have not tried this.
- **An administrator can read everything.** If you work with an administrator account, a program that gets you to confirm a prompt of Windows, or finds a way around that prompt, has the keys.

### The service on Windows

The service runs under an account that exists only for it and has no right to gain. From a standard account, and from an administrator account whose program was not started with "Run as administrator", every one of these attempts was refused: opening the process, its threads or its access token, reading its files, stopping or changing the service, replacing its program, changing the list of users, and joining its pipe. This is tested with the installed service on Windows Server 2025. An administrator who uses the right to debug other programs does the same each time and finds the key, so the attempts do work when nothing is in their way.

- **With a standard account it is a boundary**, like the service on Linux.
- **With an administrator account it only raises the effort.** A program of yours asks for administrator rights, you click on "Yes", and it can read the memory of the service. Microsoft does not treat that prompt as a security boundary, and ways around it are known. `tdkd status` says so whenever your account is an administrator.
- **The encryption does not help against other users of the computer.** Windows encrypts what opens the vault with a key that every program on the computer may use. Only the access list of the folder keeps others out, so a copy of the folder in another place gives the keys away. We tested this with a copy.
- **Somebody can take the name of the pipe while the service is stopped.** The service then does not start, and `tdkd` refuses to talk to the other program, because another account serves the pipe. We tested this.

## Known limits

These are the places where the protection is weaker than you might expect.

### Key sources

A key in the vault (`local-vault`) has none of the limits in this section. [Key sources](key-sources.md) explains the choice.

- **A key from an environment variable is readable for a moment.** Between the start of the broker and the point where it protects itself, another program of yours that keeps trying can read the variable. We measured 0.17 to 0.36 ms in 60 starts, with a median of 0.21 ms, on one Linux x64 machine (AMD Ryzen 9 9950X). We have not measured it on macOS.
- **Whoever sets the variable holds the key too.** The shell or the secret manager that starts `unlock` has the key in plain text, for as long as it runs.
- **A helper program is not protected.** While `op`, `bws` or another helper runs, your other programs can read its memory and its environment.
- **The checksum of a helper covers only its main file**, not the libraries, settings or other programs it uses.

### Memory and disk

- **A request leaves copies of the key.** The libraries for HTTP and TLS copy the key into buffers of their own, which the broker cannot wipe. They are as protected as the key itself, and they disappear when the broker ends at `lock`.
- **Swap and hibernation.** The broker does not keep its memory out of the swap space or a hibernation image. Encrypt both if somebody could get at the disk.
- **Twelve hours.** An unlocked L1 broker keeps the keys for 12 hours unless you lock it. They include the time the computer sleeps, but while it sleeps nothing is wiped: the keys stay in memory until it wakes up. The time cannot be changed, and [logging out](setup-and-unlock.md#when-you-log-out) does not always end it. The service has no time limit.

### The vault

- **Guessing.** Whoever has a copy of `vault.age` and `identity.age` can try passphrases without limit. The generated passphrase has about 77 bits.
- **Old copies stay valid.** A new passphrase does not change copies of the vault that exist already. Replace the keys at their providers if somebody may have a copy and the old passphrase.
- **The check for an older vault is no secret.** The broker notices when the vault is older than the last one it saw. The number it compares with is plain text in `vault-generation`, so a program of yours can change both.

### The network

- **A changed copy of the key is not found.** The broker looks for the key itself in an answer. An endpoint that sends it back in another form, such as Base64, gets it past the check. Keys shorter than 16 characters are not searched for at all.
- **Plain http on this machine proves nothing.** If you declare [an endpoint with `http` and a key](custom-endpoints.md#plain-http-works-only-on-this-machine), the program that answers at that port gets the key. While your server is not running, any program on the machine can take the port, also one of another account. L2 does not help, because the service sends the key to the same port. `tdkd-broker` asks before it accepts such an endpoint. With `https` and a certificate of your own authority, the gap is closed.
- **An error can show a part of a key.** `tdkd` prints the error of a provider [as it came](providers.md#when-a-call-fails), so that you see the real reason. Some providers quote a part of the key in it. The broker withholds only an answer with the whole key, so that part can end up in your terminal, in the transcript of an agent and at the company that runs the agent.
- **A refusal can look like another error.** With a [list of models](profiles.md#give-a-profile-a-list-of-models), `tdkd` stops when a model or a content filter refuses, but it knows that only from the code of the provider. TypeSafe and Cloudflare document none. At OpenRouter, `permission_denied` can come from a guardrail of your account as well as from a missing right. In these cases, the same content goes to the next model of the list.
- **No check for revoked certificates.** A certificate that was revoked but has not expired is accepted.
- **The certificate authorities of the system are trusted**, including those your administrator added. On macOS the broker reads only the list in `/etc/ssl/cert.pem`, so an authority from a keychain does not count there. An endpoint of your own can be limited to [its own authority](custom-endpoints.md#use-a-private-certificate-authority).
- **The provider sees everything you send.** Redact before you ask. [Providers](providers.md#what-leaves-your-machine) says who receives what.

### Settings that agents can edit

`config.json` and `.agents/.tdkd.json` hold no secret, and an agent can change them.

- It can select another profile. Every unlocked profile can be reached by name anyway, so a profile is not a boundary between projects. Unlock only what you need.
- It can change the [list of models](profiles.md#give-a-profile-a-list-of-models) of a profile, and the change stays. Your content can then go to any provider whose key is in an unlocked profile. An agent can do the same for one question with `--provider`. The allowed models and the budgets still hold, because the broker checks them.
- It can change the [limits for batches](providers.md#limit-how-fast-a-batch-asks), so that a batch asks faster. The provider then refuses more requests, and each of them counts towards the budget. These limits protect nothing: what stops an agent that asks too much is the budget, which the broker checks.
- It can add or change a [local endpoint](custom-endpoints.md#a-model-on-this-machine-without-a-key). `tdkd` looks there first when `--provider` names one, so a false entry can receive a question and invent the answer. It never gets a key, and it cannot take the name of a built-in provider.

### Installing

- **A first installation can be given an older release.** Whoever controls the answer to "which release is the newest?" can name an old one with a valid signature. When programs are installed already, the install script and `tdkd-broker update` refuse to go back unless you name the version. [Install and update](install-and-update.md#what-the-install-script-checks) tells you what to compare.
- **OpenSSL and musl are inside the Linux programs.** Their security fixes reach you only with a new release of `tdkd`.

### The audit log

It is not rotated and grows until you move it away. At L1 it belongs to you, so your programs can change it. [Budget and audit log](budget-and-audit.md) has more.

### A key in the wrong place

A key is protected only when you type it at the prompt that asks for it. `tdkd-broker profile set-models` and `tdkd-broker rate-limit set` cannot know that a word is a key and not a name, so a key given there as a profile, a provider or a model can end up in `config.json` as plain text. A key that is used as a model id is also sent to the provider and written into the [audit log](budget-and-audit.md#the-audit-log). Replace such a key at its provider, and delete it from these files.

## How these statements are checked

The tests below run on every change, on Linux x64 and arm64, most of them also on macOS x64 and arm64, and those for Windows on Windows Server 2025. The end-to-end tests attack the published programs.

| Statement | Tests |
|---|---|
| Memory, environment, debugger and crash dump | [MemoryProbeTests](../tests/Tdkd.E2E.Tests/Leak/MemoryProbeTests.cs), [MemoryDumpTests](../tests/Tdkd.E2E.Tests/Leak/MemoryDumpTests.cs) |
| No key in output, files or logs | [KeyExposureTests](../tests/Tdkd.E2E.Tests/Leak/KeyExposureTests.cs), [DaemonProcessTests](../tests/Tdkd.E2E.Tests/Leak/DaemonProcessTests.cs) |
| Variables have no effect | [LibraryVariableTests](../tests/Tdkd.E2E.Tests/EnvHijack/LibraryVariableTests.cs), [NetworkVariableTests](../tests/Tdkd.E2E.Tests/EnvHijack/NetworkVariableTests.cs), [RuntimeVariableTests](../tests/Tdkd.E2E.Tests/EnvHijack/RuntimeVariableTests.cs) |
| Fixed addresses and paths | [RouteTests](../tests/Tdkd.E2E.Tests/Routes/RouteTests.cs), [FixedBindingTests](../tests/Tdkd.E2E.Tests/Routes/FixedBindingTests.cs) |
| Answers that repeat the key | [RepeatedKeyTests](../tests/Tdkd.E2E.Tests/CustomEndpoint/RepeatedKeyTests.cs), [JsonEscapesTests](../tests/Tdkd.Broker.Tests/Daemon/JsonEscapesTests.cs), with a list of models: [FallbackTests](../tests/Tdkd.E2E.Tests/ModelOrder/FallbackTests.cs) |
| Limits and the allowed models | [BudgetTests](../tests/Tdkd.E2E.Tests/Budget/BudgetTests.cs), [ModelListTests](../tests/Tdkd.E2E.Tests/Routes/ModelListTests.cs) |
| No download of certificates | [IntermediateCertificateTests](../tests/Tdkd.Broker.Tests/Daemon/IntermediateCertificateTests.cs) |
| False brokers | [OtherUserListenerTests](../tests/Tdkd.E2E.Tests/FakeBroker/OtherUserListenerTests.cs), [SocketTakeoverTests](../tests/Tdkd.E2E.Tests/FakeBroker/SocketTakeoverTests.cs) |
| macOS: memory, debugger and crash dump | [BrokerMemoryTests](../tests/Tdkd.E2E.Tests/MacOS/BrokerMemoryTests.cs) |
| macOS: inserted libraries | [InsertedLibraryTests](../tests/Tdkd.E2E.Tests/MacOS/InsertedLibraryTests.cs) |
| Windows: memory, threads, access token and dump | [UnlockedBrokerTests](../tests/Tdkd.E2E.Tests/Windows/UnlockedBrokerTests.cs), [ProcessProbeTests](../tests/Tdkd.E2E.Tests/Windows/ProcessProbeTests.cs) |
| Windows: libraries next to the programs | [PlantedLibraryTests](../tests/Tdkd.E2E.Tests/Windows/PlantedLibraryTests.cs) |
| Windows: false brokers, and programs that join the pipe | [PipeTakeoverTests](../tests/Tdkd.E2E.Tests/Windows/PipeTakeoverTests.cs), [PipeOwnerTests](../tests/Tdkd.E2E.Tests/Windows/PipeOwnerTests.cs) |
| Commands refuse to run without a terminal | [NoTerminalTests](../tests/Tdkd.E2E.Tests/Unlock/NoTerminalTests.cs), [VaultProtectionTests](../tests/Tdkd.Broker.Tests/Commands/VaultProtectionTests.cs) |
| Install and update refuse a folder that others can change, and an older release | [ShellInstallScriptTests](../tests/Tdkd.E2E.Tests/Install/ShellInstallScriptTests.cs), [UpdateCommandTests](../tests/Tdkd.E2E.Tests/Install/UpdateCommandTests.cs), [WriteAccessAclTests](../tests/Tdkd.Broker.Tests/Update/WriteAccessAclTests.cs) |
| Keys from variables and helpers | [EnvironmentKeyTests](../tests/Tdkd.E2E.Tests/KeySources/EnvironmentKeyTests.cs), [HelperKeyTests](../tests/Tdkd.E2E.Tests/KeySources/HelperKeyTests.cs) |
| The service on Linux and macOS, attacked by an ordinary user | [KeyExposureTests](../tests/Tdkd.E2E.Tests/Service/KeyExposureTests.cs), [ServiceUseTests](../tests/Tdkd.E2E.Tests/Service/ServiceUseTests.cs), [InstallationTests](../tests/Tdkd.E2E.Tests/Service/InstallationTests.cs) |
| What protects the service on one system alone | Linux: [SystemdServiceTests](../tests/Tdkd.E2E.Tests/Service/SystemdServiceTests.cs), macOS: [LaunchdServiceTests](../tests/Tdkd.E2E.Tests/Service/LaunchdServiceTests.cs) |
| The service on Windows, attacked by a standard user and an administrator | [KeyExposureTests](../tests/Tdkd.E2E.Tests/WindowsService/KeyExposureTests.cs), [ServiceUseTests](../tests/Tdkd.E2E.Tests/WindowsService/ServiceUseTests.cs), [InstallationTests](../tests/Tdkd.E2E.Tests/WindowsService/InstallationTests.cs), [ServiceFilesTests](../tests/Tdkd.Broker.Tests/Platform/Windows/ServiceFilesTests.cs) |

Where this page says that something was not tried or not tested, no test covers it.
