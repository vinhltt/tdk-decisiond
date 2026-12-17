#!/usr/bin/env bash
# Creates a key pair like the release key for one dry run: private.pem and public.pem in the given folder.
#
#   eng/ci/create-throwaway-key.sh <folder>
set -euo pipefail

folder="${1:?usage: eng/ci/create-throwaway-key.sh <folder>}"

umask 077
mkdir -p "$folder"
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -out "$folder/private.pem" 2>/dev/null
openssl pkey -in "$folder/private.pem" -pubout -out "$folder/public.pem"
