# tdk-decisions agent instructions

## What this repo is

A product codebase, not a skill or plugin. It builds two C# .NET 10 Native AOT binaries:

- `tdkd`, the client that agents run;
- `tdkd-broker`, the broker that only the user runs. It holds provider keys in memory and adds auth headers to upstream
  requests, so an agent gets typed judgments (noul, choice, score) from decision models without ever reading a key.

Releases ship through GitHub Releases with an install script and a signed `SHA256SUMS`.

## Rules

- Write normal product code and tests; there is no code budget.
- `skills/tdkd/` is the exception: an agent skill that stays prompt-only (`SKILL.md` and references), with no scripts or
  hooks. The binaries implement everything it describes, and it must match the binary's commands, flags and exit codes.
- Never read, print or log a provider key, vault passphrase or recovery key.
  - Keys move only through paths that do not echo them: stdin, a pty, or `gh secret set NAME < file`.
  - Leak scans use `command grep -raF -f <keyfile> <dir>` and report only the exit code. Without `-a`, or through a
    shell wrapper around `grep`, binary files can be skipped.
- Tests use throwaway vaults and configs in a temp directory, and `SentinelKey` fake keys unless a test calls a real
  provider.
- Outside tests, an agent runs only client commands (`tdkd status`, `models`, `decide`, `decide-batch`, `is`, `choose`,
  `score`), and `tdkd skill install` when the user asks for it.
  Every `tdkd-broker` command is for the user only. No flag or variable may bypass the broker's TTY checks.
- Examples and fixtures use `sample` or `SAMPLE`.
- C# files use PascalCase names; other files use kebab-case.

## Build and test

- Host: exactly the .NET SDK in `global.json`, without a Native AOT toolchain. Run `dotnet build tdk-decisions.slnx
  -warnaserror` and `dotnet test tdk-decisions.slnx --filter 'FullyQualifiedName!~E2E'` on the host.
- Native AOT publish, `age` interop tests and `gcore` run in the podman rootless dev image (`eng/Containerfile`)
  through `eng/dev.sh <cmd>`, run from the repo root.
- Do not install toolchains on the host and do not use the Docker daemon.
- Linux binaries are static musl executables, so no preload library can run inside the process that holds the keys.
  Publish them with `eng/dev.sh dotnet publish src/Tdkd.<Client|Broker> -c Release -r linux-musl-x64 -o
  artifacts/linux-x64`. Release assets keep the platform names `linux-x64` and `linux-arm64`.
- `tests/Tdkd.E2E.Tests` runs against published binaries: set `TDKD_BIN_DIR` to their directory.
- The `SecurityControl` configuration builds a broker without its protections. It exists only as the negative control of
  the security tests and is never released.
- Every project has a lock file. After changing a package or the pinned SDK, run `dotnet restore
  --force-evaluate` and commit the lock files.
- Run heavy builds and tests through `ak host gate -- <cmd>` when `ak` is available.

## CI and releases

- `ci.yml` runs on every pull request and on `main`. It calls `ci-platform.yml` once for each Linux and Windows platform
  and `ci-macos.yml` once for each macOS architecture, on a native runner, so a missing runner holds back only its own
  platform. macOS does everything in one job, because its runners are scarce. The jobs only call scripts in `eng/ci/`. No
  job of it may read a secret, because the code of a pull request runs there.
- `live-providers.yml` and `release.yml` read secrets. They never get a pull request trigger.
- Pin every action to a commit SHA. A test that means nothing on one system skips itself there and says why. In the security
  jobs a skipped test is a failure; a test for Linux alone also has the trait `OnlyOn=Linux`, which leaves it out on macOS.
- `gh workflow run release.yml -f dry_run=true` builds a whole release that is signed with a throwaway key and published
  nowhere. Only a `v*` tag makes a release.
- After a release, point the `tdkd` entry of `.claude-plugin/marketplace.json` at it in a PR to `main`: `ref` to the tag,
  `sha` to its commit and `version` to its number. Claude Code, Codex and OMP install the skill from that entry.

## Commits

- Conventional commits with no AI references.
- Keep plan IDs, phase numbers and acceptance-criteria codes out of code comments, test names, file names and commit
  messages. Describe the behavior or invariant instead.
- Work on a branch and merge into `main` through a squash-merged PR.
