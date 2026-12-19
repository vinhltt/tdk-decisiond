#!/usr/bin/env bash
# What sudo runs when a program is named without its path, and how a job can be read and held back without the text that
# launchctl prints. Needs no build.
. "$(dirname "$0")/common.sh"
account="_tdkd"
label="sample.macspike"
plist="/Library/LaunchDaemons/$label.plist"

own="$HOME/.local/bin"
mkdir -p "$own"
printf '#!/bin/sh\necho "program of the user, run as uid $(id -u)"\n' >"$own/sample-tool"
chmod 755 "$own/sample-tool"
result launchd "sudo with a program from a folder of the user" "$(PATH="$own:$PATH" sudo sample-tool 2>&1 | head -n 1)"
result launchd "secure_path in the settings of sudo" "$(sudo grep -rhE '^[^#]*secure_path' /etc/sudoers /etc/sudoers.d 2>&1 | head -n 2 | tr '\n' ' ')(end)"

sudo dseditgroup -o create -i 471 "$account" >/dev/null 2>&1
sudo sysadminctl -addUser "$account" -UID 471 -GID 471 -roleAccount >/dev/null 2>&1

# load_job <keys>: replaces the job, as a command that changed its file has to.
load_job() {
  sudo launchctl bootout "system/$label" >/dev/null 2>&1
  printf '<?xml version="1.0" encoding="UTF-8"?>\n<plist version="1.0"><dict><key>Label</key><string>%s</string><key>UserName</key><string>%s</string><key>GroupName</key><string>%s</string><key>ProgramArguments</key><array><string>/bin/sleep</string><string>600</string></array>%s</dict></plist>\n' \
    "$label" "$account" "$account" "$1" | sudo tee "$plist" >/dev/null
  sudo chown root:wheel "$plist"
  sudo chmod 644 "$plist"
  local started
  started="$(perl -MTime::HiRes=time -e 'print time')"
  sudo launchctl bootstrap system "$plist" >"$WORK/bootstrap.txt" 2>&1
  bootstrap="exit=$? $(first_lines "$WORK/bootstrap.txt")"
  for _ in 1 2 3 4 5 6 7 8 9 10 11 12 13 14 15; do
    pgrep -u "$account" -x sleep >/dev/null && break
    sleep 0.2
  done
  took="$(perl -MTime::HiRes=time -e 'printf "%.1f", time - $ARGV[0]' "$started")s"
}
seen() { pgrep -u "$account" -x sleep >"$WORK/pids"; echo "pgrep exit=$? count=$(wc -l <"$WORK/pids" | tr -d ' ')"; }
known() { launchctl print "system/$label" >/dev/null 2>&1; echo "print exit=$?"; }

result launchd "before any job" "$(seen) $(known)"
load_job ""
result launchd "job without RunAtLoad and KeepAlive" "bootstrap $bootstrap; $(seen) $(known)"
running='<key>RunAtLoad</key><true/><key>KeepAlive</key><dict><key>SuccessfulExit</key><false/></dict><key>ThrottleInterval</key><integer>5</integer>'
load_job "$running"
result launchd "the same job loaded again with both keys" "bootstrap $bootstrap; after $took $(seen) $(known)"
result launchd "seen by a user without rights" "$(sudo -u "$TDKD_STANDARD_USER" pgrep -u "$account" -x sleep >/dev/null; echo "pgrep exit=$?") $(sudo -u "$TDKD_STANDARD_USER" launchctl print "system/$label" >/dev/null 2>&1; echo "print exit=$?")"
broken=0
for _ in 1 2 3 4 5 6 7 8 9 10; do
  load_job "$running"
  case "$bootstrap" in "exit=0"*) ;; *) broken=$((broken + 1)); last="$bootstrap" ;; esac
done
result launchd "bootout and bootstrap ten times in a row" "failed=$broken ${last:-} last one after $took $(seen)"
sudo launchctl bootout "system/$label"
sudo rm -f "$plist"
sudo dscl . -delete "/Users/$account"
sudo dscl . -delete "/Groups/$account"
