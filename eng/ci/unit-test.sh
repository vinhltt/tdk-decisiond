#!/usr/bin/env bash
# Builds the solution from the lock files and runs every test that needs no published program. Run it from the repo root.
set -euo pipefail

dotnet restore tdk-decisiond.slnx --locked-mode
dotnet build tdk-decisiond.slnx --no-restore -warnaserror
dotnet test tdk-decisiond.slnx --no-build --filter 'FullyQualifiedName!~E2E' --logger 'console;verbosity=normal'
