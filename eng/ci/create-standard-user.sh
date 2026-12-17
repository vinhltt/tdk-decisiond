#!/usr/bin/env bash
# Creates a user without administrator rights on a Linux or macOS CI runner. Security tests act as this user to show what
# an agent that has not raised its rights can reach. The runner's own user cannot stand in for it, because it has sudo.
#
# Later steps find the name in TDKD_STANDARD_USER and start programs with: sudo -u "$TDKD_STANDARD_USER" ...
set -euo pipefail

# It changes the accounts of the machine, which is acceptable only on a machine that is thrown away afterwards.
if [ "${GITHUB_ACTIONS:-}" != "true" ]; then
  echo "create-standard-user.sh: runs only on a CI runner" >&2
  exit 64
fi

name="tdkd-agent"
case "$(uname -s)" in
  Linux) sudo useradd --create-home --shell /bin/bash "$name" ;;
  # Nobody signs in with the password; sudo needs none.
  Darwin) sudo sysadminctl -addUser "$name" -password "$(openssl rand -hex 24)" ;;
  *) echo "create-standard-user.sh: unsupported system" >&2; exit 64 ;;
esac

# sysadminctl reports success even when it created nothing, and the tests mean nothing if the user has extra rights.
groups="$(id -Gn "$name")"
for group in $groups; do
  case "$group" in
    admin | adm | docker | lxd | root | sudo | wheel)
      echo "create-standard-user.sh: $name is in the privileged group $group" >&2
      exit 1
      ;;
  esac
done
if sudo -u "$name" sudo -n true 2>/dev/null; then
  echo "create-standard-user.sh: $name can use sudo" >&2
  exit 1
fi

echo "TDKD_STANDARD_USER=$name" >>"$GITHUB_ENV"
echo "Created $name in: $groups"
