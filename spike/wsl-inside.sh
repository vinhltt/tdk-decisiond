#!/bin/sh
# Runs inside WSL as a user without rights. $1 is the name of the distribution.
echo "id = $(id)"
echo "osrelease = $(cat /proc/sys/kernel/osrelease)"
echo "proc version = $(cat /proc/version)"
for file in /proc/sys/fs/binfmt_misc/*; do echo "binfmt $file = $(head -1 "$file" 2>&1)"; done
echo "wsl.conf = $(cat /etc/wsl.conf 2>&1 | tr '\n' '|')"
echo "WSL variables = $(env | grep -i -E '^WSL' | cut -d= -f1 | tr '\n' ' ')"
echo "file of root, read directly (control) = $(cat /root/secret 2>&1)"
wsl=/mnt/c/Windows/System32/wsl.exe
[ -f "$wsl" ] || wsl="/mnt/c/Program Files/WSL/wsl.exe"
echo "interop sockets = $(ls -la /run/WSL 2>&1 | tr '\n' '|')"
echo "wsl.exe = $(ls -l "$wsl" 2>&1)"
export WSL_UTF8=1 WSLENV="${WSLENV:+$WSLENV:}WSL_UTF8"
echo "root through wsl.exe = $("$wsl" -d "$1" -u root -- id 2>&1 | tr -d '\000' | head -3)"
echo "file of root through wsl.exe = $("$wsl" -d "$1" -u root -- cat /root/secret 2>&1 | tr -d '\000' | head -3)"
# A program may point to the socket of another session, whatever its own variables say.
for socket in /run/WSL/*_interop; do
  [ -S "$socket" ] || continue
  echo "root through $socket = $(WSL_INTEROP="$socket" "$wsl" -d "$1" -u root -- id 2>&1 | tr -d '\000' | head -1)"
done
echo "end"
