#!/usr/bin/env bash
# Runs a command inside the rootless podman dev image, with the current
# directory mounted at /src. Run it from the repo root (or the root of the
# tree you want to build), because only that directory is visible inside.
#
#   eng/dev.sh dotnet publish src/Tdkd.Broker -c Release -r linux-musl-x64 -o out
#   eng/dev.sh sh -c 'age --version && clang --version | head -1'
#
# User namespace: the podman rootless default is used on purpose, not
# --userns=keep-id. With the default mapping, root inside the container is the
# invoking host user, so files written to /src belong to the host user and the
# NuGet cache mounts at root's home without extra HOME/NUGET_PACKAGES plumbing.
# keep-id would add an ID-mapped copy of the image layers and needs a writable
# home for a non-root user, which the SDK image does not provide.
#
# Environment:
#   TDKD_DEV_IMAGE        image to run (default localhost/tdkd-dev:10.0)
#   TDKD_DEV_NUGET_CACHE  host directory for the shared NuGet package cache
#   TDKD_DEV_PODMAN_ARGS  extra arguments for podman run, split on whitespace
set -euo pipefail

if [ "$#" -eq 0 ]; then
  echo "usage: eng/dev.sh <command> [args...]" >&2
  exit 64
fi

if ! command -v podman >/dev/null 2>&1; then
  echo "eng/dev.sh: podman is required (rootless); the Docker daemon is not supported" >&2
  exit 69
fi

image="${TDKD_DEV_IMAGE:-localhost/tdkd-dev:10.0}"
nuget_cache="${TDKD_DEV_NUGET_CACHE:-${XDG_CACHE_HOME:-$HOME/.cache}/tdkd-dev/nuget}"

if ! podman image exists "$image"; then
  echo "eng/dev.sh: image $image not found; build it with:" >&2
  echo "  podman build -t $image -f eng/Containerfile eng/" >&2
  exit 69
fi

mkdir -p "$nuget_cache"

tty_args=()
if [ -t 0 ] && [ -t 1 ]; then
  tty_args=(-t)
fi

extra_args=()
if [ -n "${TDKD_DEV_PODMAN_ARGS:-}" ]; then
  read -r -a extra_args <<<"$TDKD_DEV_PODMAN_ARGS"
fi

exec podman run --rm -i "${tty_args[@]}" \
  -v "$PWD":/src \
  -w /src \
  -v "$nuget_cache":/root/.nuget/packages \
  "${extra_args[@]}" \
  "$image" "$@"
