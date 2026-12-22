#!/usr/bin/env bash
# Run by the server admin with sudo:   sudo bash 02-lan-firewall.sh 192.168.0.0/24 192.168.1.0/24
# Steps 1-3 only: opens the API port 5082 and the portal port 5083 to the office networks given (both office subnets:
# the server is on 192.168.1.x, the office PCs and the NAS on 192.168.0.x), nothing from the internet.
# Undo at Step 4 with: sudo ufw delete allow from <subnet> to any port 5082 proto tcp (and the same for 5083)
# Rootless Docker publishes ports as a normal listener, so ufw applies to it (root Docker would bypass ufw).
set -euo pipefail
[[ $EUID -eq 0 ]] || { echo "Run with sudo."; exit 1; }
[[ $# -ge 1 ]] || { echo "Give the office subnets, e.g. 192.168.0.0/24 192.168.1.0/24"; exit 1; }
for SUBNET in "$@"; do
  # Private office ranges only: never 0.0.0.0/0 or a public range.
  [[ $SUBNET =~ ^(192\.168|10\.|172\.(1[6-9]|2[0-9]|3[01])\.)[0-9./]*/(1[6-9]|2[0-9]|3[0-2])$ ]] \
    || { echo "Refused: $SUBNET is not a private office subnet (like 192.168.0.0/24)."; exit 1; }
  ufw allow from "$SUBNET" to any port 5082 proto tcp comment 'TindahanMate API (LAN, Sprint 10 steps 1-3)'
  ufw allow from "$SUBNET" to any port 5083 proto tcp comment 'TindahanMate portal (LAN, Sprint 10 steps 2-3)'
done
ufw status numbered | grep -E '508[23]|Status'
