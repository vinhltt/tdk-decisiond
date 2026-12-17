#!/usr/bin/env bash
# Decides what a run of release.yml builds and writes version and dry_run to GITHUB_OUTPUT.
#
# Only a pushed tag makes a release. A run started by hand is always a dry run, whatever branch or tag it is started on, and
# asking for anything else by hand is an error.
set -euo pipefail

fail() {
  echo "::error::$*"
  exit 1
}

case "${GITHUB_EVENT_NAME:?}" in
  push)
    version="${GITHUB_REF#refs/tags/v}"
    [[ "$version" =~ ^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$ ]] ||
      fail "The tag must be v and three numbers, such as v1.2.3, but it is ${GITHUB_REF#refs/tags/}."
    dry_run=false
    ;;
  workflow_dispatch)
    [ "${DRY_RUN:-}" = "true" ] || fail "Only a v* tag makes a release. Start this workflow by hand with dry_run=true."
    version="0.0.0-dryrun"
    dry_run=true
    ;;
  *) fail "A release cannot start from the event $GITHUB_EVENT_NAME." ;;
esac

{
  echo "version=$version"
  echo "dry_run=$dry_run"
} >>"${GITHUB_OUTPUT:?}"
echo "version $version, dry run: $dry_run"
