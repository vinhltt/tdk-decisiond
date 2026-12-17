#!/usr/bin/env bash
# Runs the program as a LaunchDaemon under an account of its own, and looks at it from outside.
. "$(dirname "$0")/common.sh"
new_secret
account="_tdkd"
label="sample.macspike"
plist="/Library/LaunchDaemons/$label.plist"
home="/Library/Application Support/macspike-service"
program="/Library/Application Support/macspike-program/macspike"

limited 60 sudo sysadminctl -addUser "$account" -UID 471 -roleAccount -fullName "sample service" -shell /usr/bin/false -home /var/empty >"$WORK/account.txt" 2>&1
result service "account from sysadminctl -roleAccount" "exit=$? $(first_lines "$WORK/account.txt" 4) id: $(id "$account" 2>&1) record: $(dscl . -read "/Users/$account" UserShell NFSHomeDirectory IsHidden PrimaryGroupID 2>&1 | tr '\n' ' ')"
if ! id "$account" >/dev/null 2>&1; then
  for entry in "UniqueID 399" "PrimaryGroupID 20" "UserShell /usr/bin/false" "NFSHomeDirectory /var/empty" "IsHidden 1"; do
    sudo dscl . -create "/Users/$account" $entry
  done
  result service "account from dscl" "$(id "$account" 2>&1)"
fi

sudo mkdir -p "$home" "$(dirname "$program")"
sudo cp "$TARGETS/runtime-library/macspike" "$program"
sudo cp "$secret_file" "$home/identity"
sudo chown -R "$account" "$home"
sudo chmod 700 "$home"
sudo chmod 600 "$home/identity"
result service "program folder" "$(ls -lde "$(dirname "$program")" "$program" "/Library/Application Support" 2>&1)"

# install_job <extra keys>: the job reads the sentinel like an identity file and then stays.
install_job() {
  sudo launchctl bootout "system/$label" >/dev/null 2>&1
  sudo rm -f "$home"/ready "$home"/log
  cat >"$WORK/job.plist" <<EOF
<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0"><dict>
<key>Label</key><string>$label</string>
<key>UserName</key><string>$account</string>
<key>ProgramArguments</key><array><string>$program</string>$arguments</array>
<key>RunAtLoad</key><true/>
<key>StandardErrorPath</key><string>$home/log</string>
<key>StandardOutPath</key><string>$home/log</string>
$1
</dict></plist>
EOF
  sudo cp "$WORK/job.plist" "$plist"
  sudo chown root:wheel "$plist"
  sudo chmod 644 "$plist"
  sudo plutil -lint "$plist" >/dev/null || result service "plist" "HARNESS-ERROR invalid"
  sudo launchctl bootstrap system "$plist" >"$WORK/bootstrap.txt" 2>&1
  bootstrap=$?
  sleep 3
}

arguments="<string>hold</string><string>--secret-file=$home/identity</string><string>--ready-file=$home/ready</string>"
install_job ""
pid="$(sudo cat "$home/ready" 2>/dev/null)"
result service "job with UserName" "bootstrap=$bootstrap $(first_lines "$WORK/bootstrap.txt") process: $(ps -o user=,pid=,ppid=,command= -p "${pid:-0}" 2>&1) log: $(sudo cat "$home/log" 2>&1 | tail -n 2)"
if [ -n "$pid" ]; then
  result service "identity file read by the user" "$(cat "$home/identity" 2>&1 | sed 's/SAMPLE.*/SECRET-READ/')"
  result service "environment read by the user" "$("$TOOLS/memread" arguments "$pid" "$secret_file")"
  result service "memory read by the user" "$("$TOOLS/memread-debugger" control "$pid" "$secret_file")"
  result service "memory read by root" "$(sudo "$TOOLS/memread-debugger" control "$pid" "$secret_file")"
  limited 60 xcrun lldb --batch --no-lldbinit -p "$pid" -o detach >"$WORK/lldb.txt" 2>&1
  result service "lldb by the user" "$(grep -i -E 'error|attached|stopped' "$WORK/lldb.txt" | head -n 2)"
  kill -9 "$pid" 2>"$WORK/kill.txt"
  result service "kill by the user" "exit=$? $(cat "$WORK/kill.txt")"
  launchctl bootout "system/$label" >"$WORK/bootout.txt" 2>&1
  result service "bootout by the user" "exit=$? $(cat "$WORK/bootout.txt")"
fi

# Who makes the folder of the socket, which is gone after every restart of the machine?
arguments="<string>serve</string><string>--socket=/var/run/macspike/broker.sock</string><string>--count=1</string><string>--ready-file=$home/ready</string>"
sudo rm -rf /var/run/macspike
install_job ""
result service "socket folder missing, job without rights" "ready=$(sudo cat "$home/ready" 2>&1) $(sudo tail -n 1 "$home/log" 2>&1 | cut -c1-200)"
sudo mkdir -m 755 /var/run/macspike
sudo chown "$account" /var/run/macspike
install_job ""
result service "socket folder made before by root" "ready=$(sudo cat "$home/ready" 2>&1) $(ls -la /var/run/macspike 2>&1 | tail -n 2)"

# A folder of the service that stays. The job needs no rights, also after it was killed and left its socket behind.
run="/Library/Application Support/macspike-run"
sudo mkdir -m 755 "$run"
sudo chown "$account" "$run"
arguments="<string>serve</string><string>--socket=$run/broker.sock</string><string>--count=2</string><string>--open-to-everyone</string><string>--ready-file=$home/ready</string>"
for round in first "after a kill that left the socket behind"; do
  install_job ""
  limited 5 "$TARGETS/runtime/macspike" connect --socket="$run/broker.sock" --leave >"$WORK/connect.txt" 2>&1
  result service "socket in a folder of the service, $round" "ready=$(sudo cat "$home/ready" 2>&1) $(ls -la "$run" 2>&1 | tail -n 1) $(cat "$WORK/connect.txt")"
  sudo pkill -9 -u "$account" macspike
  sleep 1
done
rm -f "$run/broker.sock" 2>"$WORK/remove.txt"
result service "socket replaced by the user" "exit=$? $(cat "$WORK/remove.txt")"
mv "$run" "$run-moved" 2>"$WORK/remove.txt"
result service "socket folder moved by the user" "exit=$? $(cat "$WORK/remove.txt")"

sockets() { echo "<key>Sockets</key><dict><key>broker</key><dict><key>SockPathName</key><string>$1</string><key>SockPathMode</key><integer>438</integer></dict></dict>"; }
arguments="<string>hold</string><string>--ready-file=$home/ready</string>"
sudo rm -rf /var/run/macspike /var/run/macspike.sock
install_job "$(sockets /var/run/macspike/broker.sock)"
result service "socket of launchd, folder missing" "bootstrap=$bootstrap $(first_lines "$WORK/bootstrap.txt") $(ls -la /var/run/macspike 2>&1 | tail -n 2)"
install_job "$(sockets /var/run/macspike.sock)"
result service "socket of launchd directly in /var/run" "bootstrap=$bootstrap $(first_lines "$WORK/bootstrap.txt") $(ls -la /var/run/macspike.sock 2>&1)"
limited 5 "$TARGETS/runtime/macspike" connect --socket=/var/run/macspike.sock --leave >"$WORK/connect.txt" 2>&1
result service "client at the socket of launchd" "$(cat "$WORK/connect.txt")"

sudo launchctl bootout "system/$label" >/dev/null 2>&1
sudo rm -rf "$plist" "$home" "$(dirname "$program")" "$run" /var/run/macspike /var/run/macspike.sock
sudo dscl . -delete "/Users/$account"
result service "account removed" "$(id "$account" 2>&1)"
