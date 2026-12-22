#!/usr/bin/env bash
# Run ONCE by the server admin with sudo:   sudo bash 01-create-pos-user.sh
# Creates the POS's own Linux user `fursevenpos` (no password login, no sudo) with its own ROOTLESS Docker, its data folder
# /srv/tindahanmate (mode 700) and a memory/CPU cap for everything it runs (docs/SPRINT-10.md §3.1).
# It does NOT touch kwatroserv, the root Docker, Caddy or the other containers. Safe to run again.
set -euo pipefail

POS_USER=fursevenpos
DATA=/srv/tindahanmate

[[ $EUID -eq 0 ]] || { echo "Run with sudo."; exit 1; }

echo "== 1/7 Packages for rootless Docker"
apt-get update -qq
# NEEDRESTART_SUSPEND: don't let Ubuntu restart containerd/dockerd, which the other projects' containers use.
export NEEDRESTART_SUSPEND=1
apt-get install -y -qq uidmap dbus-user-session systemd-container slirp4netns curl git openssl
# Docker's own repo ships the rootless extras; Ubuntu's docker.io package ships rootlesskit separately.
apt-get install -y -qq docker-ce-rootless-extras 2>/dev/null || apt-get install -y -qq rootlesskit

echo "== 2/7 User $POS_USER (no password, no sudo, private home)"
if ! id "$POS_USER" >/dev/null 2>&1; then
  useradd --create-home --shell /bin/bash "$POS_USER"
fi
passwd -l "$POS_USER" >/dev/null
chmod 700 "/home/$POS_USER"
if id -nG "$POS_USER" | grep -qwE 'sudo|docker|adm'; then
  echo "WARNING: $POS_USER is in sudo/docker/adm. Remove it: gpasswd -d $POS_USER <group>"; exit 1
fi
grep -q "^$POS_USER:" /etc/subuid || usermod --add-subuids 200000-265535 --add-subgids 200000-265535 "$POS_USER"

echo "== 3/7 Data folder $DATA (mode 700)"
install -d -o "$POS_USER" -g "$POS_USER" -m 700 "$DATA"

echo "== 4/7 AppArmor: allow rootlesskit to use user namespaces (Ubuntu 24.04+ blocks it by default)"
RLK=$(command -v rootlesskit || true)
if [[ -n "$RLK" && -d /etc/apparmor.d ]]; then
  PROFILE="/etc/apparmor.d/$(echo "${RLK#/}" | tr / .)"
  cat > "$PROFILE" <<APP
abi <abi/4.0>,
include <tunables/global>

"$RLK" flags=(unconfined) {
  userns,
  include if exists <local/$(basename "$PROFILE")>
}
APP
  systemctl restart apparmor.service
fi

echo "== 5/7 Memory and CPU cap for everything $POS_USER runs"
UID_POS=$(id -u "$POS_USER")
install -d "/etc/systemd/system/user-$UID_POS.slice.d"
cat > "/etc/systemd/system/user-$UID_POS.slice.d/50-tindahanmate-limits.conf" <<CONF
[Slice]
MemoryMax=2560M
CPUQuota=200%
CONF
# Lets rootless Docker apply the per-container memory limits in docker-compose.yml.
install -d /etc/systemd/system/user@.service.d
cat > /etc/systemd/system/user@.service.d/delegate.conf <<CONF
[Service]
Delegate=cpu cpuset io memory pids
CONF
systemctl daemon-reload

echo "== 6/7 Keep $POS_USER's services running without a login (linger)"
loginctl enable-linger "$POS_USER"
sleep 2

echo "== 7/7 Rootless Docker for $POS_USER"
machinectl shell "$POS_USER@" /bin/bash -lc '
  set -e
  dockerd-rootless-setuptool.sh install >/dev/null
  systemctl --user enable --now docker
  grep -q DOCKER_HOST ~/.bashrc || echo "export DOCKER_HOST=unix://\$XDG_RUNTIME_DIR/docker.sock" >> ~/.bashrc
  DOCKER_HOST=unix://$XDG_RUNTIME_DIR/docker.sock docker info --format "Rootless Docker {{.ServerVersion}}, security: {{.SecurityOptions}}"
'

echo
echo "Done. Check that kwatroserv cannot see the POS: as kwatroserv, 'ls /srv/tindahanmate' must say Permission denied"
echo "and 'sudo docker ps' (root Docker) must NOT list tm-postgres / tm-api."
echo "Next: sudo bash 02-lan-firewall.sh 192.168.0.0/24 192.168.1.0/24   (the office subnets)"
