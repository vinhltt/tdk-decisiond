#!/usr/bin/env bash
# Where the account of the service can be found, what a process of root that acts as it may read, and how it lets a user in.
. "$(dirname "$0")/common.sh"
new_secret
account="_tdkd"
program="$TARGETS/runtime-library/macspike"

limited 60 sudo dseditgroup -o create -i 471 "$account" >"$WORK/group.txt" 2>&1
result accounts "group of its own" "exit=$? $(first_lines "$WORK/group.txt" 2) $(dscl . -read "/Groups/$account" PrimaryGroupID 2>&1 | tr '\n' ' ')"
limited 60 sudo sysadminctl -addUser "$account" -UID 471 -GID 471 -roleAccount -fullName "sample service" >"$WORK/account.txt" 2>&1
result accounts "account in that group" "exit=$? id: $(id "$account" 2>&1)"
result accounts "lines for the account in /etc/passwd" "$(grep -c "^$account:" /etc/passwd)"
result accounts "lines for the user in /etc/passwd" "$(grep -c "^$(id -un):" /etc/passwd)"
result accounts "getpwnam_r for the account" "$("$program" accounts --name="$account" 2>&1 | tr '\n' ' ')"
result accounts "getpwnam_r for the user" "$("$program" accounts --name="$(id -un)" 2>&1 | tr '\n' ' ')"
result accounts "getpwnam_r for a name nobody has" "$("$program" accounts --name=sample-nobody 2>&1 | tr '\n' ' ')"
result accounts "variables of sudo" "$(sudo sh -c 'echo "SUDO_UID=$SUDO_UID SUDO_USER=$SUDO_USER"')"

folder="/Library/Application Support/macspike-rights"
sudo mkdir -p "$folder"
files=""
for owner in root:admin root:wheel "root:$account" "$account:$account"; do
  file="$folder/$(echo "$owner" | tr ':' '-')"
  sudo cp "$secret_file" "$file"
  sudo chown "$owner" "$file"
  sudo chmod 640 "$file"
  files="$files${files:+,}$file"
done
result accounts "read as the service" "$(sudo "$program" accounts --read-as=471:471 --file="$files" 2>&1 | tr '\n' ' ')"
result accounts "read as the service, with its own groups only" "$(sudo "$program" accounts --read-as=471:471 --own-groups-only --file="$files" 2>&1 | tr '\n' ' ')"

inbox="$folder/inbox"
sudo mkdir "$inbox"
for name in listed closed; do sudo cp "$secret_file" "$inbox/$name"; done
sudo chown -R "$account" "$inbox"
sudo chmod 600 "$inbox"/listed "$inbox"/closed
sudo chmod 755 "$inbox"
sudo cp "$program" "$folder/macspike"
result accounts "access list set by the account with calls only" "$(sudo -u "$account" "$folder/macspike" accounts --admit="$(id -u)" --file="$inbox/listed" 2>&1 | head -n 2 | tr '\n' ' ') $(sudo ls -le "$inbox" | tr '\n' ' ')"
read_as() { "$@" 2>&1 | sed 's/SAMPLE.*/read/' | cut -c1-120 | head -n 1; }
result accounts "file with the list, user on it" "$(read_as cat "$inbox/listed")"
result accounts "file with the list, user not on it" "$(read_as sudo -u "$TDKD_STANDARD_USER" cat "$inbox/listed")"
result accounts "file without a list, the same user" "$(read_as cat "$inbox/closed")"

result accounts "manual of launchctl about its output" "$(man launchctl | col -b | grep -i -B 2 -A 2 -E 'not api|rely on' | tr -s ' \n' ' ' | cut -c1-900)"
sudo dscl . -delete "/Users/$account"
sudo dscl . -delete "/Groups/$account"
result accounts "removed" "$(id "$account" 2>&1) $(dscl . -read "/Groups/$account" 2>&1 | head -n 1)"
