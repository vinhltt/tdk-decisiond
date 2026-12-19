#!/usr/bin/env bash
# Which launchctl commands of a user without rights reach a job of the system?
set -u
agent="$TDKD_STANDARD_USER"
label=sample-probe
plist=/Library/LaunchDaemons/$label.plist
sudo tee "$plist" >/dev/null <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>Label</key><string>$label</string>
<key>ProgramArguments</key><array><string>/bin/sleep</string><string>86399</string></array>
<key>UserName</key><string>_www</string>
<key>RunAtLoad</key><true/>
<key>KeepAlive</key><dict><key>SuccessfulExit</key><false/></dict>
</dict></plist>
EOF
sudo chmod 644 "$plist"; sudo chown root:wheel "$plist"
pid() { pgrep -U _www -f 'sleep 86399' | tr '\n' ' '; }
fresh() { sudo launchctl bootout system/$label 2>/dev/null; sleep 1; sudo launchctl enable system/$label; sudo launchctl bootstrap system "$plist"; sleep 1; }
try() {
  local who="$1"; shift
  fresh
  local before after out code
  before="$(pid)"
  if [ "$who" = agent ]; then out="$(sudo -n -H -u "$agent" -- "$@" 2>&1)"; code=$?
  elif [ "$who" = su ]; then out="$(sudo -n su "$agent" -c "$*" 2>&1)"; code=$?
  else out="$("$@" 2>&1)"; code=$?; fi
  sleep 2
  after="$(pid)"
  echo "RESULT|$who|$*|exit $code|before $before|after $after|disabled: $(launchctl print-disabled system | grep $label)|$(echo "$out" | tr '\n' ' ' | cut -c1-200)"
}
csrutil status; sw_vers -productVersion
for who in agent su runner; do
  try $who launchctl kickstart -k system/$label
  try $who launchctl kill SIGTERM system/$label
  try $who launchctl kill SIGKILL system/$label
  try $who launchctl disable system/$label
  try $who launchctl unload "$plist"
  try $who launchctl unload -w "$plist"
  try $who launchctl bootout system/$label
  try $who launchctl bootout system "$plist"
  try $who launchctl stop $label
  try $who launchctl remove $label
done
sudo launchctl bootout system/$label; sudo rm -f "$plist"
exit 0
