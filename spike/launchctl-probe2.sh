#!/usr/bin/env bash
# What can a user without rights do to a job of the system besides restarting it? Root does the same as a control.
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
<key>KeepAlive</key><true/>
</dict></plist>
EOF
sudo chmod 644 "$plist"; sudo chown root:wheel "$plist"
state() { sudo ps -axo user=,pid=,state=,command= -E -ww | grep -E '86399|77777' | grep -v grep | grep -E '^_www' | tr -s ' ' | tr '\n' ';' | cut -c1-260; }
fresh() { sudo launchctl bootout system/$label 2>/dev/null; sleep 1; sudo launchctl bootstrap system "$plist"; sleep 1; }
as() { local who="$1"; shift; if [ "$who" = root ]; then sudo -n "$@" 2>&1; else sudo -n -H -u "$agent" -- "$@" 2>&1; fi; }
report() { echo "RESULT|$1|$2|$(echo "$3" | tr '\n' ' ' | cut -c1-220)|$(state)"; }
launchctl help kickstart 2>&1 | head -20; launchctl help debug 2>&1 | head -20
for who in agent root; do
  fresh
  out="$(as $who launchctl debug system/$label --environment SAMPLE_VARIABLE=sample; echo "exit $?"; as $who launchctl kickstart -k system/$label; echo "exit $?")"; sleep 2
  report $who "debug --environment, kickstart -k" "$out"
  fresh
  out="$(as $who launchctl debug system/$label --program /bin/sleep -- sleep 77777; echo "exit $?"; as $who launchctl kickstart -k system/$label; echo "exit $?")"; sleep 2
  report $who "debug --program, kickstart -k" "$out"
  fresh
  out="$(as $who launchctl debug system/$label --stdout /tmp/probe-$who --stderr /tmp/probe-$who; echo "exit $?"; as $who launchctl kickstart -k system/$label; echo "exit $?")"; sleep 2
  report $who "debug --stdout, kickstart -k" "$out $(ls -l /tmp/probe-$who 2>&1)"
  fresh
  out="$(as $who launchctl kickstart -s -k system/$label; echo "exit $?")"; sleep 3
  report $who "kickstart -s -k" "$out"
  fresh
  out="$(for i in 1 2 3 4 5 6 7 8; do as $who launchctl kickstart -k system/$label; done; echo "exit $?")"
  report $who "kickstart -k eight times, at once" "$out"
  sleep 12
  report $who "the same 12 seconds later" ""
  fresh
  out="$(as $who launchctl attach -k -s system/$label </dev/null & sleep 5; sudo pkill -f 'launchctl attach' )"
  report $who "attach" "$out"
  fresh
  out="$(as $who launchctl config system umask 000; echo "exit $?"; as $who launchctl config system path /tmp/sample; echo "exit $?"; as $who launchctl setenv SAMPLE_GLOBAL sample; echo "exit $?"; as $who launchctl limit core unlimited unlimited; echo "exit $?"; as $who launchctl kickstart -k system/$label; echo "exit $?")"; sleep 2
  report $who "config, setenv and limit" "$out $(launchctl limit core)"
  [ $who = root ] && sudo launchctl unsetenv SAMPLE_GLOBAL
  fresh
  out="$(as $who launchctl print system/$label | grep -iE 'pid|state|environment|program|arguments|stdout|umask' )"
  report $who "print" "$out"
done
sudo launchctl bootout system/$label; sudo rm -f "$plist"
exit 0
