#!/usr/bin/env bash
# Run by the server admin with sudo:   sudo bash 02-lan-firewall.sh 192.168.1.0/24
# Steps 1-3 only: opens the API port 5082 and the portal port 5083 to the office LAN, nothing from the internet.
# Undo at Step 4 with: sudo ufw delete allow from <subnet> to any port 5082 proto tcp (and the same for 5083)
# Rootless Docker publishes ports as a normal listener, so ufw applies to it (root Docker would bypass ufw).
set -euo pipefail
[[ $EUID -eq 0 ]] || { echo "Run with sudo."; exit 1; }
SUBNET=${1:?Give the LAN subnet, e.g. 192.168.1.0/24}
ufw allow from "$SUBNET" to any port 5082 proto tcp comment 'TindahanMate API (LAN, Sprint 10 steps 1-3)'
ufw allow from "$SUBNET" to any port 5083 proto tcp comment 'TindahanMate portal (LAN, Sprint 10 steps 2-3)'
ufw status numbered | grep -E '508[23]|Status'
