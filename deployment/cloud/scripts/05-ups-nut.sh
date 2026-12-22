#!/usr/bin/env bash
# Run ONCE by the server admin with sudo, with the UPS's USB cable plugged into the server:
#   sudo bash 05-ups-nut.sh            check and set up
#   sudo bash 05-ups-nut.sh --test     only show what the UPS reports (battery, load), change nothing
# Sets up the free NUT (Network UPS Tools) so the WHOLE server shuts down cleanly when the UPS battery runs low during
# a power cut (docs/SPRINT-10.md §3.4). It affects every project on the server, not just the POS: that is the point,
# a clean shutdown protects all their databases. Sales are never lost: the tills keep them and upload later.
# Also set in the BIOS: "Restore on AC power loss" = Power On, so the server starts again when power returns.
# Safe to run again. An existing NUT setup is kept unless you add --replace (the old files are saved first).
set -euo pipefail

[[ $EUID -eq 0 ]] || { echo "Run with sudo."; exit 1; }
MODE=${1:-}

echo "== 1/4 Package"
NEEDRESTART_SUSPEND=1 apt-get install -y -qq nut usbutils

echo "== 2/4 Is the UPS on USB?"
lsusb | grep -Ei 'ups|power|apc|cyber|eaton|powercom|megatec|phoenix|blazer' || \
  echo "(No UPS name in lsusb. Check the USB cable; many UPS show as 'HID' or by maker number. Continuing.)"
nut-scanner -U -q 2>/dev/null | sed -n '1,12p' || true

if [[ $MODE == --test ]]; then
  upsc ups@localhost 2>/dev/null | grep -E '^(device|ups\.status|battery\.charge|battery\.runtime|ups\.load)' \
    || echo "NUT isn't running yet. Run without --test to set it up."
  exit 0
fi

if [[ -f /etc/nut/ups.conf ]] && grep -q '^\[' /etc/nut/ups.conf && [[ $MODE != --replace ]]; then
  echo "NUT is already set up on this server (/etc/nut/ups.conf). Nothing changed. Use --replace to redo it."
  exit 0
fi

echo "== 3/4 Settings (old files saved in /etc/nut/before-tindahanmate-$(date +%Y%m%d%H%M))"
SAVE=/etc/nut/before-tindahanmate-$(date +%Y%m%d%H%M)
install -d -m 750 "$SAVE"
cp -a /etc/nut/*.conf /etc/nut/*.users "$SAVE"/ 2>/dev/null || true
PASS=$(head -c 24 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | head -c 24)
umask 027
cat > /etc/nut/nut.conf <<CONF
MODE=standalone
CONF
cat > /etc/nut/ups.conf <<CONF
# The UPS on this server's USB port. usbhid-ups fits most UPS with a USB cable; if the driver doesn't start, run
# nut-scanner -U and use the driver it names (e.g. nutdrv_qx or blazer_usb for many low-cost models).
[ups]
  driver = usbhid-ups
  port = auto
  desc = "Office UPS"
CONF
cat > /etc/nut/upsd.conf <<CONF
LISTEN 127.0.0.1 3493
CONF
cat > /etc/nut/upsd.users <<CONF
[upsmon]
  password = $PASS
  upsmon primary
CONF
cat > /etc/nut/upsmon.conf <<CONF
MONITOR ups@localhost 1 upsmon $PASS primary
MINSUPPLIES 1
# Shut down when the UPS says the battery is low (the UPS decides how low; usually a few minutes left).
SHUTDOWNCMD "/sbin/shutdown -h +0"
POLLFREQ 5
POLLFREQALERT 5
FINALDELAY 5
CONF
unset PASS
chown root:nut /etc/nut/*.conf /etc/nut/upsd.users
chmod 640 /etc/nut/*.conf /etc/nut/upsd.users

echo "== 4/4 Start"
systemctl enable --now nut-driver-enumerator.service nut-server.service nut-monitor.service >/dev/null 2>&1 || true
systemctl restart nut-driver-enumerator.service nut-server.service nut-monitor.service || true
sleep 3
if upsc ups@localhost ups.status 2>/dev/null; then
  echo "OK: the server sees the UPS (OL = on mains power, OB = on battery, LB = battery low)."
  upsc ups@localhost 2>/dev/null | grep -E '^(battery\.charge|battery\.runtime|ups\.load):' || true
else
  echo "The UPS driver didn't start. Run: sudo nut-scanner -U , put the driver it names in /etc/nut/ups.conf,"
  echo "then: sudo systemctl restart nut-driver-enumerator nut-server nut-monitor"
fi
echo "Test later (outside business hours): unplug the UPS from the wall and watch: upsc ups@localhost ups.status"
