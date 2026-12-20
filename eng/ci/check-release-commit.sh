#!/usr/bin/env bash
# Stops a release when the commit of its tag is not on main, or when the CI run of that commit on main did not succeed.
# A pushed tag decides what is signed and published, so the tag must name a commit that was tested the way every merge is.
#
# Needs the commands of the gh program, the token of the workflow with the right to read the repository and its workflow runs,
# and GITHUB_SHA and GITHUB_REPOSITORY. It reads no secret. With WARN_ONLY=true a failure is a warning, which a dry run uses to
# show what a real release would meet.
set -euo pipefail

sha="${GITHUB_SHA:?}"
repository="${GITHUB_REPOSITORY:?}"
warn_only="${WARN_ONLY:-false}"

problem() {
  if [ "$warn_only" = "true" ]; then
    echo "::warning::A release would stop here: $*"
    exit 0
  fi

  echo "::error::$* Nothing was published. Tag a commit of main whose CI run succeeded; when it is only running or failed by chance, run the failed jobs of this release again after it is green."
  exit 1
}

# GitHub compares main with the commit: "identical" or "behind" means that main contains the commit.
if ! relation="$(gh api "repos/$repository/compare/main...$sha" --jq .status)"; then
  problem "could not ask GitHub whether $sha is on main."
fi

case "$relation" in
  identical | behind) ;;
  *) problem "The commit $sha is not on main (it is $relation of main)." ;;
esac

# Only the run that the push to main started counts. A run that somebody started by hand may have tested nothing.
if ! runs="$(gh run list --repo "$repository" --workflow ci.yml --commit "$sha" --branch main --event push --limit 20 \
  --json status,conclusion --jq '.[] | "\(.status) \(.conclusion)"')"; then
  problem "could not ask GitHub for the CI runs of $sha."
fi

if printf '%s\n' "$runs" | grep -qx 'completed success'; then
  echo "The commit $sha is on main and its CI run succeeded."
  exit 0
fi

if printf '%s\n' "$runs" | grep -Eq '^(queued|in_progress|waiting|requested|pending) '; then
  problem "The CI run of $sha on main is still running."
elif printf '%s\n' "$runs" | grep -q '^completed '; then
  problem "The CI run of $sha on main did not succeed."
else
  problem "There is no run of ci.yml for $sha on main."
fi
