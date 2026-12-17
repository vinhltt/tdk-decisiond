#!/usr/bin/env bash
# Checks that the Linux programs in a folder are fully static and start on distributions with different C libraries.
#
#   eng/ci/check-static-linux.sh artifacts/linux-x64
#
# A program with an interpreter or a needed library is loaded by ld.so, and then LD_PRELOAD can run code inside it.
set -euo pipefail

folder="${1:?usage: eng/ci/check-static-linux.sh <folder>}"
folder="$(cd "$folder" && pwd)"

for program in tdkd tdkd-broker; do
  headers="$(readelf --wide --program-headers --dynamic "$folder/$program")"
  case "$headers" in
    *LOAD*) ;;
    *) echo "check-static-linux.sh: readelf shows no segments of $program" >&2; exit 1 ;;
  esac
  case "$headers" in
    *INTERP* | *NEEDED*)
      echo "check-static-linux.sh: $program is not static:" >&2
      grep -E 'INTERP|NEEDED' <<<"$headers" >&2
      exit 1
      ;;
  esac
  echo "$program: no INTERP, no NEEDED"
done

for image in docker.io/library/debian:12 docker.io/library/ubuntu:24.04; do
  for program in tdkd tdkd-broker; do
    version="$(podman run --rm --network none -v "$folder":/programs:ro "$image" "/programs/$program" --version)"
    echo "$image: $program $version"
  done
done
