#!/usr/bin/env bash
# Watches the POS server and emails you when something stops and when it works again (docs/SPRINT-18.md). Run AS fursevenpos;
# its timer runs `run` every 5 minutes.
#   tm-watch.sh status      what is fine and what is not, now
#   tm-watch.sh test-mail   send one email, to check the mailbox settings
# The address is ALERT_EMAIL in /srv/tindahanmate/.env (or PORTAL_ADMIN_EMAIL), sent through the portal's mailbox (SMTP_...).
# It can't tell you that the whole server or its internet is off: the free outside checks in README "Alerts" do that.
set -euo pipefail

DATA=${TM_DATA:-/srv/tindahanmate}
ENV_FILE=$DATA/.env
STATE=$DATA/watch
LATE_BACKUP_HOURS=30
FULL_DISK_PERCENT=85
AGAIN_HOURS=24
export DOCKER_HOST=${DOCKER_HOST:-unix://${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/docker.sock}
[[ $(id -un) == fursevenpos || ${TM_TEST:-0} == 1 ]] || { echo "Run as fursevenpos."; exit 1; }
umask 077
install -d -m 700 "$STATE"

setting() { # a value from .env without its quotes; empty when it isn't there
  local v
  v=$(grep "^$1=" "$ENV_FILE" 2>/dev/null | tail -n1 | cut -d= -f2-) || true
  v=${v%$'\r'}
  if [[ $v == \'*\' || $v == \"*\" ]]; then v=${v:1:-1}; fi
  printf '%s' "$v"
}

answers() { curl -fsS --noproxy '*' -m 15 -o /dev/null "$1" 2>/dev/null; }
runs() { [[ $(docker inspect -f '{{.State.Running}}' "$1" 2>/dev/null) == true ]]; }

# Each check says nothing when all is well, or one line about what is wrong.
check_api() { answers "http://$LAN:5082/api/health" || echo "The API does not answer. Tills keep selling, but nothing is uploaded."; }
check_portal() { answers "http://$LAN:5083/health" || echo "The owner portal does not answer."; }
check_provider() {
  answers "http://localhost:5084/health" || { echo "The provider portal does not answer."; return 0; }
  [[ $(setting PROVIDER_LAN) == on ]] || return 0
  # Trusts only the portal's own certificate, like the chosen PCs do.
  if ! openssl x509 -in "$DATA/provider-lan.crt" -noout -checkend $((30 * 86400)) >/dev/null 2>&1; then
    echo "The certificate of the provider portal ends within 30 days. Run: sudo tm-admin-portal renew"
  elif ! curl -fsS --noproxy '*' -m 15 -o /dev/null --cacert "$DATA/provider-lan.crt" "https://$LAN:5443/health" 2>/dev/null; then
    echo "The provider portal does not answer on the office network. It still opens through SSH."
  fi
}
check_database() { docker exec tm-postgres pg_isready -q -d tindahanmate 2>/dev/null || echo "The database does not answer."; }
check_internet() {
  [[ -n $(setting CLOUDFLARE_TUNNEL_TOKEN) ]] || return 0
  if ! runs tm-edge || ! runs tm-tunnel; then echo "The connection to the internet (tm-edge, tm-tunnel) is not running."; return 0; fi
  answers "${TM_PUBLIC:-https://pos.fourseventechnology.com}/api/health" || echo "The server can't be reached through the internet address."
}
check_disk() {
  local used
  used=$(df --output=pcent "$DATA" | tail -n1 | tr -dc '0-9')
  ((used < FULL_DISK_PERCENT)) || echo "The server's disk is $used% full."
}
check_backup() {
  [[ -f $DATA/backup-recipient.txt ]] || return 0
  local last ok=0
  last=$(grep -E '^[^ ]+ (OK|FAIL) ' "$DATA/backups/status.txt" 2>/dev/null | tail -n1) || true
  if [[ $last == *" FAIL "* ]]; then echo "The last backup failed: ${last#* FAIL }"; return 0; fi
  if [[ -n $last ]]; then ok=$(date -d "${last%% *}" +%s 2>/dev/null) || ok=0; fi
  (($(date +%s) - ok < LATE_BACKUP_HOURS * 3600)) || echo "There is no good backup of the last $LATE_BACKUP_HOURS hours."
}
CHECKS=(database api portal provider internet disk backup)

mail() { # $1 = subject, $2 = text
  local to user pass host port url quoted
  to=$(setting ALERT_EMAIL); [[ -n $to ]] || to=$(setting PORTAL_ADMIN_EMAIL)
  user=$(setting SMTP_USER); pass=$(setting SMTP_PASSWORD)
  host=$(setting SMTP_HOST); host=${host:-smtp.hostinger.com}
  port=$(setting SMTP_PORT); port=${port:-465}
  [[ -n $to && -n $user && -n $pass ]] || { echo "No email sent: fill ALERT_EMAIL and SMTP_PASSWORD in $ENV_FILE."; return 1; }
  url="smtp://$host:$port"
  if [[ $port == 465 ]]; then url="smtps://$host:$port"; fi
  quoted=${pass//\\/\\\\}; quoted=${quoted//\"/\\\"}
  printf 'From: TindahanMate server <%s>\r\nTo: %s\r\nSubject: %s\r\nDate: %s\r\nMessage-ID: <%s@tindahanmate>\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n%s\r\n' \
    "$user" "$to" "$1" "$(date -R)" "$(date +%s%N)" "$2" > "$STATE/mail.txt"
  # The password goes in through a pipe, so no other user of the server sees it in the list of programs.
  printf 'user = "%s:%s"\n' "$user" "$quoted" \
    | curl -sS -m 60 -K - --ssl-reqd --url "$url" --mail-from "$user" --mail-rcpt "$to" -T "$STATE/mail.txt"
}

# Two bad checks in a row before an email, so an update or a restart of one minute stays quiet. A check that is bad has one
# line in its own file: how many times in a row, and when the last email went out (0 = none yet).
cmd_run() {
  exec 9> "$STATE/lock"
  flock -n 9 || exit 0
  local name wrong count sent now down="" up="" subject
  local -a tell=() clear=()
  now=$(date +%s)
  for name in "${CHECKS[@]}"; do
    wrong=$("check_$name")
    count=0; sent=0
    if [[ -s $STATE/$name ]]; then read -r count sent < "$STATE/$name"; fi
    if [[ -z $wrong ]]; then
      if ((sent > 0)); then up+="Working again: $name."$'\n'; clear+=("$name"); else : > "$STATE/$name"; fi
      continue
    fi
    echo "$name: $wrong"
    count=$((count + 1))
    echo "$count $sent" > "$STATE/$name"
    if ((count >= 2 && now - sent >= AGAIN_HOURS * 3600)); then down+="$wrong"$'\n'; tell+=("$name:$count"); fi
  done
  [[ -n $down$up ]] || return 0
  subject="TindahanMate: working again"
  if [[ -n $down ]]; then subject="TindahanMate: the server needs you"; fi
  # An email that could not be sent is tried again at the next check.
  if mail "$subject" "$down$up"$'\n'"Checked $(TZ=Asia/Manila date '+%b %d, %I:%M %p'), Philippine time."$'\n'"On the server: tm-watch.sh status, and tm-logs.sh for the errors."; then
    for name in "${tell[@]}"; do echo "${name#*:} $now" > "$STATE/${name%%:*}"; done
    for name in "${clear[@]}"; do : > "$STATE/$name"; done
  fi
}

cmd_status() {
  local name wrong to
  for name in "${CHECKS[@]}"; do
    wrong=$("check_$name")
    printf '%-9s %s\n' "$name" "${wrong:-fine}"
  done
  to=$(setting ALERT_EMAIL); [[ -n $to ]] || to=$(setting PORTAL_ADMIN_EMAIL)
  if [[ -n $to && -n $(setting SMTP_PASSWORD) ]]; then echo "Emails go to $to."
  else echo "Emails are OFF: fill ALERT_EMAIL and SMTP_PASSWORD in $ENV_FILE."; fi
}

LAN=$(setting LAN_BIND)
case ${1:-} in
  run) cmd_run ;;
  status) cmd_status ;;
  test-mail) mail "TindahanMate: test" "Alerts from your POS server reach you." && echo "Sent. Look in your inbox, and in Spam." ;;
  *) sed -n '2,8p' "$0"; exit 2 ;;
esac
