#!/usr/bin/env bash
# Run ONCE by the server admin with sudo:
#   sudo bash 04-nas-backup-mount.sh //192.168.0.99/LINUXServer/pos
# Mounts the POS's own NAS folder at /mnt/nas-tm for fursevenpos ONLY (docs/SPRINT-10.md §3.1 and §3.3), installs the
# free `age` encryption tool and makes the backup encryption key.
#
# NAS login: the owner chose (Dec 22) to use the EXISTING NAS user, not a separate one. The Linux side stays separate:
# this mount is owned by fursevenpos, mode 700, so kwatroserv can't open /mnt/nas-tm. But the `pos` folder is inside
# the shared folder LINUXServer, so anything that mounts LINUXServer with that NAS user (e.g. /mnt/nas) can see the
# backup file names and could delete them; it can't read them, because every backup is encrypted. A separate NAS user
# with access to `pos` only would close that (re-run with RENEW_NAS_LOGIN=1 to switch later).
# The script asks for the NAS user and password once and keeps them in a root-only file (never printed).
# It does NOT touch /mnt/nas, kwatroserv, Caddy or other containers. Safe to run again.
set -euo pipefail

POS_USER=fursevenpos
DATA=/srv/tindahanmate
MNT=/mnt/nas-tm
CRED=/etc/tindahanmate/nas-tm.cred
SHARE=${1:?Give the NAS folder, e.g. //192.168.0.99/LINUXServer/pos}

[[ $EUID -eq 0 ]] || { echo "Run with sudo."; exit 1; }
id "$POS_USER" >/dev/null 2>&1 || { echo "Run 01-create-pos-user.sh first."; exit 1; }
UID_POS=$(id -u "$POS_USER"); GID_POS=$(id -g "$POS_USER")

echo "== 1/4 Packages (cifs-utils for the NAS, age for encryption)"
# NEEDRESTART_SUSPEND: Ubuntu would otherwise restart services such as containerd, which the OTHER projects'
# Docker containers use. Nothing here needs a service restart.
NEEDRESTART_SUSPEND=1 apt-get install -y -qq cifs-utils age

echo "== 2/4 NAS login for the POS (root-only file, never printed)"
install -d -m 700 /etc/tindahanmate
if [[ ! -f $CRED ]] || [[ ${RENEW_NAS_LOGIN:-0} == 1 ]]; then
  read -rp "NAS user (the existing one, or a POS-only user): " NAS_USER
  read -rsp "NAS password for $NAS_USER (not shown): " NAS_PASS; echo
  umask 077
  printf 'username=%s\npassword=%s\n' "$NAS_USER" "$NAS_PASS" > "$CRED"
  unset NAS_PASS
fi
chmod 600 "$CRED"; chown root:root "$CRED"

echo "== 3/4 Mount $SHARE at $MNT (owner $POS_USER, mode 700/600; nobody else can list it)"
install -d -m 700 -o "$POS_USER" -g "$POS_USER" "$MNT"
# No `noperm`: Linux must check the 700/600 modes, or every local user (kwatroserv, posadmin) could open the mount.
# A rerun replaces an older line (early versions had noperm) and remounts.
OPTS="credentials=$CRED,uid=$UID_POS,gid=$GID_POS,file_mode=0600,dir_mode=0700,vers=3.0,nofail,_netdev,x-systemd.mount-timeout=30"
LINE="$SHARE $MNT cifs $OPTS 0 0"
if grep -qE "[[:space:]]$MNT[[:space:]]" /etc/fstab; then
  sed -i "\#[[:space:]]$MNT[[:space:]]#c\\$LINE" /etc/fstab
else
  echo "$LINE" >> /etc/fstab
fi
systemctl daemon-reload
umount "$MNT" 2>/dev/null || true
mount "$MNT"
sudo -u "$POS_USER" bash -c "touch '$MNT/.write-test' && rm -f '$MNT/.write-test'" \
  || { echo "Mounted, but $POS_USER can't write there. Check the NAS user's permission on the folder."; exit 1; }
findmnt -no OPTIONS "$MNT" | grep -qw noperm && { echo "The mount still has noperm. Stop and report this."; exit 1; }
if id kwatroserv >/dev/null 2>&1 && sudo -u kwatroserv ls "$MNT" >/dev/null 2>&1; then
  echo "kwatroserv can still open $MNT. Stop and report this."; exit 1
fi
echo "OK: $(findmnt -no SOURCE,FSTYPE "$MNT"), private to $POS_USER"

echo "== 4/4 Backup encryption key"
KEYDIR=$DATA/backup-key
if [[ -f $DATA/backup-recipient.txt ]]; then
  echo "Key already made (public part in $DATA/backup-recipient.txt). Not changed."
else
  install -d -m 700 -o "$POS_USER" -g "$POS_USER" "$KEYDIR"
  sudo -u "$POS_USER" bash -c "umask 077; age-keygen -o '$KEYDIR/tindahanmate-backup.key' 2>/dev/null; \
    age-keygen -y '$KEYDIR/tindahanmate-backup.key' > '$DATA/backup-recipient.txt'"
  echo
  echo "The PRIVATE backup key is in $KEYDIR/tindahanmate-backup.key (readable by $POS_USER only)."
  echo "Without it no backup can be opened. Before the first real store data:"
  echo "  1. Plug in a USB stick and copy it there:  sudo cp $KEYDIR/tindahanmate-backup.key /media/<you>/<stick>/"
  echo "     Keep a second copy somewhere safe (printed on paper, or your password manager)."
  echo "  2. Then remove it from the server:          sudo -u $POS_USER /srv/tindahanmate/app/deployment/cloud/scripts/tm-backup.sh forget-key"
  echo "  Never paste the key into chat, email or GitHub."
fi

echo
echo "Done. Check the separation: as kwatroserv, 'ls $MNT' must say Permission denied."
echo "Then as $POS_USER run install.sh again: it turns on the nightly backup timer."
