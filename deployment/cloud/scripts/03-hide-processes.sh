#!/usr/bin/env bash
# OPTIONAL, run by the server admin with sudo:   sudo bash 03-hide-processes.sh <admin-user>
# Ordinary users then see only their own processes (fursevenpos and kwatroserv cannot see each other's programs).
# Root services (Caddy, root Docker, Ollama) are not affected. <admin-user> (the sudo account) keeps the full view.
# Undo: remove the "proc /proc" line from /etc/fstab and run: sudo mount -o remount,hidepid=0 /proc
set -euo pipefail
[[ $EUID -eq 0 ]] || { echo "Run with sudo."; exit 1; }
ADMIN=${1:?Give the admin (sudo) user that should still see all processes}
getent group proc >/dev/null || groupadd --system proc
usermod -aG proc "$ADMIN"
cp -a /etc/fstab "/etc/fstab.bak.$(date +%Y%m%d%H%M%S)"
grep -qE '^proc[[:space:]]+/proc' /etc/fstab || echo 'proc /proc proc defaults,hidepid=invisible,gid=proc 0 0' >> /etc/fstab
# systemd-logind must still see sessions.
install -d /etc/systemd/system/systemd-logind.service.d
printf '[Service]\nSupplementaryGroups=proc\n' > /etc/systemd/system/systemd-logind.service.d/hidepid.conf
systemctl daemon-reload
systemctl restart systemd-logind
mount -o remount,hidepid=invisible,gid=proc /proc
echo "Done. $ADMIN must log out and in again to see all processes."
