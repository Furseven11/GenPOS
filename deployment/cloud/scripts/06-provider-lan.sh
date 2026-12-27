#!/usr/bin/env bash
# Opens the provider (admin) portal on the office network for the PCs you choose, encrypted, at https://<server>:5443.
# Password and authenticator code stay as they are. Run by the server admin with sudo. The first time:
#   sudo bash 06-provider-lan.sh on      (also installs itself as the command tm-admin-portal)
# After that:
#   sudo tm-admin-portal allow 192.168.0.111 "Office PC"   let this device through (also an address range, like 10.8.0.0/24)
#   sudo tm-admin-portal remove 192.168.0.111              shut it out again
#   sudo tm-admin-portal list                              who is let through
#   sudo tm-admin-portal tries                             addresses that tried and were stopped: shows a PC's address, also over VPN
#   sudo tm-admin-portal pc                                the line that makes a Windows PC trust the portal
#   sudo tm-admin-portal renew                             new certificate (every PC then needs the new line)
#   sudo tm-admin-portal off                               close it; the list is kept, SSH still works
# It adds firewall rules for port 5443 only and restarts only tm-provider. Other projects on this server are not touched.
# Rootless Docker publishes ports as a normal listener, so ufw applies to it (root Docker would bypass ufw).
set -euo pipefail

POS_USER=fursevenpos
DATA=/srv/tindahanmate
SELF=/usr/local/sbin/tm-admin-portal
PORT=5443
NOTE='TindahanMate admin portal'

command=${1:-help}; shift || true
if [[ $command == help ]]; then sed -n '2,14p' "$0" | cut -c3-; exit 0; fi
[[ $EUID -eq 0 ]] || { echo "Run with sudo."; exit 1; }
[[ -f $DATA/.env ]] || { echo "The POS server is not installed here ($DATA/.env is missing)."; exit 1; }
LAN=$(grep '^LAN_BIND=' "$DATA/.env" | tail -n1 | cut -d= -f2)
[[ $LAN =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || { echo "LAN_BIND in $DATA/.env is not an address: '$LAN'."; exit 1; }

as_pos() {
  local id; id=$(id -u "$POS_USER")
  (cd / && runuser -u "$POS_USER" -- env -i HOME="$(getent passwd "$POS_USER" | cut -d: -f6)" PATH="$PATH" XDG_RUNTIME_DIR="/run/user/$id" \
    bash "$DATA/app/deployment/cloud/scripts/tm-provider-lan.sh" "$1")
}

rules() { ufw status | grep -F "$LAN $PORT/tcp" || true; }
allowed() { rules | grep -w ALLOW || true; }

firewall_ready() {
  LC_ALL=C ufw status | grep -q '^Status: active' \
    || { echo "STOPPED: the firewall (ufw) is off, so every device would get in. Nothing was changed."; exit 1; }
}

# First the chosen devices, then "nobody else", then the rules that were there before: each new rule goes on top.
close_to_others() {
  rules | grep -qw DENY || ufw prepend deny log proto tcp from any to "$LAN" port "$PORT" comment "$NOTE: nobody else" >/dev/null
  rules | grep -qw DENY || { echo "STOPPED: the firewall rule could not be added. The portal was not opened."; exit 1; }
}

check_address() {
  local a=${1%/*} bits=32 part
  [[ $1 != */* ]] || bits=${1#*/}
  [[ $a =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ && $bits =~ ^[0-9]{1,2}$ ]] || { echo "'$1' is not an address like 192.168.0.111."; exit 1; }
  for part in ${a//./ }; do ((10#$part <= 255)) || { echo "'$1' is not an address like 192.168.0.111."; exit 1; }; done
  # Office and VPN addresses only (100.64-100.127 is used by VPNs such as Tailscale); never an internet address.
  [[ $a =~ ^(10\.|192\.168\.|172\.(1[6-9]|2[0-9]|3[01])\.|100\.(6[4-9]|[7-9][0-9]|1[01][0-9]|12[0-7])\.) ]] \
    || { echo "Refused: $1 is an internet address, not one of the office or VPN."; exit 1; }
  ((bits >= 24 && bits <= 32)) || { echo "Refused: $1 is too wide. The widest is /24, for example a VPN's own range."; exit 1; }
}

case $command in
  on)
    firewall_ready
    close_to_others                      # before the address opens, never after
    as_pos start
    if [[ $(realpath "$0") != "$SELF" ]]; then install -m 755 -o root -g root "$0" "$SELF"; fi
    echo "Open: https://$LAN:$PORT, for these devices only:"
    allowed | sed 's/^/  /'
    [[ -n $(allowed) ]] || echo "  (none yet: sudo tm-admin-portal allow <address> \"<name>\")" ;;
  off)
    as_pos stop
    echo "Closed. The portal opens through SSH only. The list of devices is kept for the next 'on'." ;;
  allow)
    address=${1:?Give the address of the PC and a name: allow 192.168.0.111 "Office PC"}
    name=${2:?Give it a name too: allow $address "Office PC"}
    check_address "$address"
    [[ $name =~ ^[A-Za-z0-9\ ._-]{1,40}$ ]] || { echo "Use letters, digits and spaces only in the name."; exit 1; }
    firewall_ready
    close_to_others
    ufw prepend allow proto tcp from "$address" to "$LAN" port "$PORT" comment "$NOTE: $name"
    if [[ $address == */* && $address != */32 ]]; then echo "NOTE: this lets every device in $address reach the sign-in page."; fi
    if [[ $address == "$(ip -4 route show default | awk '{print $3; exit}')" ]]; then
      echo "NOTE: this is the router's address. Everyone who comes in through the router's VPN may look the same, so they can all reach the sign-in page."
    fi ;;
  remove)
    address=${1:?Give the address to remove (see: list)}
    check_address "$address"
    ufw delete allow proto tcp from "$address" to "$LAN" port "$PORT"
    as_pos cut ;;                        # a page that is open there would go on otherwise
  list)
    if grep -q '^PROVIDER_LAN=on$' "$DATA/.env"; then echo "On: https://$LAN:$PORT"; else echo "Off (switch on: sudo tm-admin-portal on)"; fi
    allowed ;;
  tries)
    echo "Stopped in the last hour (address, how often):"
    journalctl -k --since '-1 hour' --no-pager -o cat | grep -F '[UFW ' | grep -w "DPT=$PORT" \
      | sed -nE 's/.* SRC=([0-9.]+) .*/\1/p' | sort | uniq -c | awk '{print "  " $2 "  " $1; n++} END {if (!n) print "  none"}' || true ;;
  pc)
    cert=$DATA/provider-lan.crt
    [[ -f $cert ]] || { echo "No certificate yet: sudo tm-admin-portal on"; exit 1; }
    text=$(openssl x509 -in "$cert" -outform DER | base64 -w0)
    print=$(openssl x509 -in "$cert" -noout -fingerprint -sha1 | cut -d= -f2 | tr -d ':')
    echo "On the PC, open PowerShell (not as administrator) and paste this one line. It holds nothing secret:"
    echo
    echo "\$s=[Security.Cryptography.X509Certificates.X509Store]::new('Root','CurrentUser');\$s.Open('ReadWrite');\$s.Add([Security.Cryptography.X509Certificates.X509Certificate2]::new([Convert]::FromBase64String('$text')));\$s.Close()"
    echo
    echo "Windows asks once. Answer Yes only if the thumbprint it shows is ${print}."
    echo "Then close the browser, open it again and go to https://$LAN:$PORT" ;;
  renew)
    as_pos renew
    echo "Now run 'sudo tm-admin-portal pc' and paste its line on every PC again." ;;
  *) echo "Unknown: $command. See: tm-admin-portal help"; exit 1 ;;
esac
