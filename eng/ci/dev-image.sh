#!/usr/bin/env bash
# Builds the dev image that eng/dev.sh runs in, unless it is already there. Run it from the repo root.
set -euo pipefail

image="${TDKD_DEV_IMAGE:-localhost/tdkd-dev:10.0}"

if ! podman image exists "$image"; then
  podman build -t "$image" -f eng/Containerfile eng/
fi
