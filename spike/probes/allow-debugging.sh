#!/usr/bin/env bash
# Gives whoever reads memory the best case: the machine lets a program of the user ask for the memory of another one without
# a window that asks for a password. The Mac of a developer gives that right to administrators after one password.
set -euo pipefail
sudo DevToolsSecurity -enable
sudo dseditgroup -o edit -a "$(id -un)" -t user _developer
sudo security authorizationdb write system.privilege.taskport allow
sudo security authorizationdb write system.privilege.taskport.debug allow
