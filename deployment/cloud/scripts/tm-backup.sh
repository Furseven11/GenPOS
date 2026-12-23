#!/usr/bin/env bash
# TindahanMate server backups (docs/SPRINT-10.md §3.3). Run AS fursevenpos. The nightly timer runs `run`.
#   tm-backup.sh run                    back up now: database + .env + portal keys, encrypted, to the NAS
#   tm-backup.sh verify                 restore a fresh database dump into a throwaway database and count the rows
#   tm-backup.sh status                 last result, NAS mounted?, newest copies
#   tm-backup.sh list                   backups on the NAS
#   tm-backup.sh restore-test FILE --key KEYFILE    open an encrypted backup with the private key (USB) and test it
#   tm-backup.sh restore FILE --key KEYFILE --yes-replace-live-data   put a backup back (stops the API and portal)
#   tm-backup.sh restore-account FILE --key KEYFILE --business CODE --yes   put back ONE business's missing records
#   tm-backup.sh forget-key             delete the private key from the server after copying it to a USB stick
#   tm-backup.sh offsite                copy the newest backup offsite with rclone (TM_OFFSITE in .env), keep 8 there
# Every backup is one file `tindahanmate-YYYY-MM-DD_HHMM.tar.age`, encrypted with the public key in
# /srv/tindahanmate/backup-recipient.txt (age, X25519). Only the private key, kept OFF the server, opens it.
# Kept: 14 daily and 12 monthly on the NAS (/mnt/nas-tm), plus the newest one on the server's own disk.
set -euo pipefail

DATA=${TM_DATA:-/srv/tindahanmate}
NAS=${TM_NAS:-/mnt/nas-tm}
LOCAL=$DATA/backups
STATUS=$LOCAL/status.txt
# A copy of the results (times, OK/FAIL, file names; nothing secret) that the portal dashboard reads.
PUBLIC_STATUS=$DATA/status/backup.txt
KEEP_OFFSITE=8
RECIPIENT=$DATA/backup-recipient.txt
KEYFILE_ON_SERVER=$DATA/backup-key/tindahanmate-backup.key
APP=$DATA/app
ROLES_SQL=${TM_ROLES_SQL:-$APP/deployment/cloud/db-roles.sql}
ENV_FILE=$DATA/.env
PG=${TM_PG_CONTAINER:-tm-postgres}
PG_IMAGE=postgres:17
KEYS_VOLUME=${TM_KEYS_VOLUME:-tm-portal-keys}
PROVIDER_KEYS_VOLUME=${TM_PROVIDER_KEYS_VOLUME:-tm-provider-keys}
KEEP_DAILY=14
KEEP_MONTHLY=12
export DOCKER_HOST=${DOCKER_HOST:-unix://${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/docker.sock}

[[ $(id -un) == fursevenpos || ${TM_TEST:-0} == 1 ]] || { echo "Run as fursevenpos."; exit 1; }
umask 077
install -d -m 700 "$LOCAL"

now() { date -u +%Y-%m-%dT%H:%M:%SZ; }
say() { echo "[$(now)] $*"; }
record() {
  printf '%s %s %s\n' "$(now)" "$1" "$2" >> "$STATUS"
  tail -n 200 "$STATUS" > "$STATUS.tmp" && mv "$STATUS.tmp" "$STATUS"
  install -d -m 755 "$(dirname "$PUBLIC_STATUS")" 2>/dev/null || return 0
  (umask 022; tail -n 50 "$STATUS" > "$PUBLIC_STATUS.tmp" && mv "$PUBLIC_STATUS.tmp" "$PUBLIC_STATUS") || true
}
fail() { say "FAILED: $*"; record FAIL "$*"; exit 1; }
db_user() { grep '^POSTGRES_USER=' "$ENV_FILE" | cut -d= -f2-; }

nas_ok() {
  [[ ${TM_SKIP_MOUNT_CHECK:-0} == 1 ]] && return 0   # tests only
  # The NAS must really be mounted: a dropped mount must never fill the server's own disk unnoticed.
  findmnt -t cifs,smb3 "$NAS" >/dev/null 2>&1 && touch "$NAS/.write-test" 2>/dev/null && rm -f "$NAS/.write-test"
}

# Plain files are made in a private folder and deleted on exit, whatever happens.
WORK=""
cleanup() { [[ -n $WORK && -d $WORK ]] && rm -rf "$WORK"; docker rm -f tm-restore-test >/dev/null 2>&1 || true; }
trap cleanup EXIT

dump_database() { # $1 = output file
  docker exec "$PG" pg_dump -U "$(db_user)" -d tindahanmate -Fc --no-owner > "$1" || return 1
  [[ -s $1 ]]
}

# Restores a pg_dump file into a throwaway Postgres (no network, removed after) and prints row counts.
check_dump() { # $1 = dump file
  docker rm -f tm-restore-test >/dev/null 2>&1 || true
  docker run -d --rm --name tm-restore-test --network none --memory 384m -e POSTGRES_PASSWORD=check \
    -e POSTGRES_DB=restore_test "$PG_IMAGE" >/dev/null
  for _ in $(seq 1 60); do docker exec tm-restore-test pg_isready -U postgres -d restore_test >/dev/null 2>&1 && break; sleep 1; done
  sleep 2
  # The dump gives rights to the database logins, so they must exist first.
  docker exec -i tm-restore-test psql -q -v ON_ERROR_STOP=1 -U postgres -d restore_test < "$ROLES_SQL" >/dev/null || return 1
  docker exec -i tm-restore-test pg_restore -U postgres -d restore_test --no-owner --exit-on-error < "$1" || return 1
  docker exec tm-restore-test psql -U postgres -d restore_test -tAc "
    select string_agg(format('%s.%s=%s', schemaname, relname, n_live_tup), ' ' order by schemaname, relname)
    from pg_stat_user_tables where n_live_tup > 0" 2>/dev/null || true
  local tables
  tables=$(docker exec tm-restore-test psql -U postgres -d restore_test -tAc \
    "select count(*) from information_schema.tables where table_schema not in ('pg_catalog','information_schema')")
  [[ ${tables:-0} -gt 0 ]] || return 1
  echo "tables=$tables"
}

cmd_run() {
  [[ -f $RECIPIENT ]] || fail "no backup key yet (run 04-nas-backup-mount.sh)"
  [[ -f $ENV_FILE ]] || fail "$ENV_FILE missing"
  local stamp name
  stamp=$(date +%Y-%m-%d_%H%M)
  name="tindahanmate-$stamp.tar.age"
  WORK=$(mktemp -d "$LOCAL/.work.XXXXXX")
  mkdir "$WORK/b"

  say "Database dump"
  dump_database "$WORK/b/database.dump" || fail "pg_dump failed"
  say "Settings and portal keys"
  cp "$ENV_FILE" "$WORK/b/env"
  docker run --rm --network none -v "$KEYS_VOLUME:/k:ro" --entrypoint tar "$PG_IMAGE" -C /k -cf - . > "$WORK/b/portal-keys.tar" \
    || fail "could not read the portal keys volume"
  docker run --rm --network none -v "$PROVIDER_KEYS_VOLUME:/k:ro" --entrypoint tar "$PG_IMAGE" -C /k -cf - . > "$WORK/b/provider-keys.tar" \
    || fail "could not read the provider portal keys volume"
  {
    echo "made_at=$(now)"
    echo "host=$(hostname)"
    echo "app_commit=$(git -C "$APP" log -1 --format=%h 2>/dev/null || echo unknown)"
    (cd "$WORK/b" && sha256sum database.dump env portal-keys.tar provider-keys.tar)
  } > "$WORK/b/manifest.txt"

  say "Encrypt"
  tar -C "$WORK/b" -cf - . | gzip -6 | age -R "$RECIPIENT" -o "$WORK/$name" || fail "encryption failed"
  rm -rf "$WORK/b"
  # Newest copy on the server's own disk (replaces the previous one).
  mv "$WORK/$name" "$LOCAL/$name.part" && find "$LOCAL" -maxdepth 1 -name 'tindahanmate-*.tar.age' -delete && mv "$LOCAL/$name.part" "$LOCAL/$name"

  nas_ok || fail "NAS not mounted or not writable at $NAS (newest backup kept on the server: $LOCAL/$name)"
  install -d -m 700 "$NAS/daily" "$NAS/monthly"
  cp "$LOCAL/$name" "$NAS/daily/$name.part" && mv "$NAS/daily/$name.part" "$NAS/daily/$name" || fail "copy to NAS failed"
  cmp -s "$LOCAL/$name" "$NAS/daily/$name" || fail "the copy on the NAS doesn't match"
  local month
  month=$(date +%Y-%m)
  if ! ls "$NAS/monthly/tindahanmate-$month"-* >/dev/null 2>&1; then
    cp "$LOCAL/$name" "$NAS/monthly/$name"
  fi
  # Keep the newest 14 daily and 12 monthly.
  ls -1t "$NAS/daily"/tindahanmate-*.tar.age 2>/dev/null | tail -n +$((KEEP_DAILY + 1)) | xargs -r rm -f
  ls -1t "$NAS/monthly"/tindahanmate-*.tar.age 2>/dev/null | tail -n +$((KEEP_MONTHLY + 1)) | xargs -r rm -f
  find "$NAS" -name '*.part' -mmin +60 -delete 2>/dev/null || true

  local size
  size=$(du -h "$LOCAL/$name" | cut -f1)
  [[ -f $KEYFILE_ON_SERVER ]] && say "WARNING: the private backup key is still on the server. Copy it to a USB stick, then: tm-backup.sh forget-key"
  record OK "$name $size"
  say "OK: $name ($size) on the NAS and the server"
}

cmd_verify() {
  WORK=$(mktemp -d "$LOCAL/.work.XXXXXX")
  say "Fresh dump, restored into a throwaway database"
  dump_database "$WORK/database.dump" || fail "verify: pg_dump failed"
  local counts
  counts=$(check_dump "$WORK/database.dump") || fail "verify: the dump did not restore"
  echo "$counts"
  record VERIFY_OK "$(echo "$counts" | tail -n1)"
  say "OK: the database dump restores"
}

open_backup() { # $1 = file, $2 = key file -> extracts into $WORK/b
  [[ -f $1 ]] || fail "no such backup: $1"
  [[ -f $2 ]] || fail "no such key file: $2"
  WORK=$(mktemp -d "$LOCAL/.work.XXXXXX")
  mkdir "$WORK/b"
  age -d -i "$2" "$1" | gzip -d | tar -C "$WORK/b" -xf - || fail "could not open $1 with that key"
  (cd "$WORK/b" && sed -n '/  /p' manifest.txt | sha256sum -c --quiet) || fail "the backup's contents don't match its checksums"
  sed -n '1,3p' "$WORK/b/manifest.txt"
}

cmd_restore_test() {
  open_backup "$1" "$2"
  local counts
  counts=$(check_dump "$WORK/b/database.dump") || fail "restore-test: $1 did not restore"
  echo "$counts"
  record RESTORE_TEST_OK "$(basename "$1") $(echo "$counts" | tail -n1)"
  say "OK: $(basename "$1") opens with that key and restores"
}

cmd_restore() {
  open_backup "$1" "$2"
  local compose=(docker compose --env-file "$ENV_FILE" -f "$APP/deployment/cloud/docker-compose.yml")
  [[ ${TM_NO_COMPOSE:-0} == 1 ]] && compose=(true)   # tests only: no API/portal containers to stop
  say "Saving the CURRENT state first (in case this restore is a mistake)"
  cmd_run_quiet_snapshot
  say "Stopping the API and the portals"
  "${compose[@]}" stop tm-api tm-portal tm-provider
  say "Database"
  bash "$APP/deployment/cloud/scripts/tm-db-roles.sh" || fail "restore: could not set up the database logins"
  docker exec -i "$PG" pg_restore -U "$(db_user)" -d tindahanmate --clean --if-exists --no-owner --exit-on-error \
    < "$WORK/b/database.dump" || fail "restore: pg_restore failed (API and portal are stopped; see above)"
  bash "$APP/deployment/cloud/scripts/tm-db-roles.sh" || fail "restore: could not set the rights on the restored tables (API and portal are stopped)"
  say "Portal keys"
  docker run --rm -i --network none -v "$KEYS_VOLUME:/k" --entrypoint tar "$PG_IMAGE" -C /k -xf - < "$WORK/b/portal-keys.tar"
  if [[ -f $WORK/b/provider-keys.tar ]]; then   # backups from before Sprint 16 have none
    docker run --rm -i --network none -v "$PROVIDER_KEYS_VOLUME:/k" --entrypoint tar "$PG_IMAGE" -C /k -xf - < "$WORK/b/provider-keys.tar"
  fi
  if ! cmp -s "$WORK/b/env" "$ENV_FILE"; then
    cp "$WORK/b/env" "$ENV_FILE.from-backup"
    say "NOTE: the backup's .env differs from the current one; saved as $ENV_FILE.from-backup (not swapped in)."
  fi
  "${compose[@]}" start tm-api tm-portal tm-provider
  record RESTORED "$(basename "$1")"
  say "If the backup is from an older version, run install.sh now to update its tables."
  say "Restored $(basename "$1"). Check: tm-admin.sh sync status, and sign in to the portal."
}

# Puts back the records of one business that are in the backup but no longer in the live database. It never changes or
# deletes a live record, never touches another business, and leaves sign-ins, device tokens and codes alone.
cmd_restore_account() { # $1 = file, $2 = key file, $3 = business code
  [[ $3 =~ ^[A-Za-z0-9_-]{1,40}$ ]] || fail "restore-account: not a business code: $3"
  open_backup "$1" "$2"
  check_dump "$WORK/b/database.dump" >/dev/null || fail "restore-account: $1 did not restore"
  local live=(docker exec -i "$PG" psql -qAt -v ON_ERROR_STOP=1 -U "$(db_user)" -d tindahanmate)
  local old=(docker exec -i tm-restore-test psql -qAt -v ON_ERROR_STOP=1 -U postgres -d restore_test)
  local tenant table columns
  tenant=$("${old[@]}" <<< "select id from platform.tenants where code = '$3'")
  [[ -n $tenant ]] || fail "restore-account: no business $3 in $1"
  say "Saving the CURRENT state first"
  cmd_run_quiet_snapshot
  {
    echo "begin; set local session_replication_role = replica;" # parents and children go in together
    while IFS='|' read -r table columns; do
      echo "create temp table back (like $table) on commit drop;"
      echo "copy back ($columns) from stdin;"
      # The account's own security rule picks its rows, so the backup is read exactly as the account would see it.
      "${old[@]}" <<< "set tm.tenant_id = '$tenant';
        select format('copy (select %s from %s where %s) to stdout', '$columns', '$table', qual) from pg_policies
        where format('%I.%I', schemaname, tablename) = '$table' and qual is not null and permissive = 'PERMISSIVE' limit 1 \gexec"
      echo '\.'
      echo "with put as (insert into $table ($columns) overriding system value select $columns from back on conflict do nothing returning 1)
        select '$table: ' || count(*) || ' put back' from put having count(*) > 0;"
      echo "drop table back;"
    done < <("${old[@]}" <<< "select format('%I.%I', p.schemaname, p.tablename), string_agg(quote_ident(c.column_name), ', ' order by c.ordinal_position)
        from (select distinct schemaname, tablename from pg_policies where schemaname in ('platform', 'identity', 'sync', 'reporting')
              and tablename not in ('activation_codes', 'device_refresh_tokens', 'device_nonces')) p
        join information_schema.columns c on c.table_schema = p.schemaname and c.table_name = p.tablename and c.is_generated = 'NEVER'
        group by 1")
    echo "commit;"
  } > "$WORK/account.sql" || fail "restore-account: could not read $3 from the backup"
  "${live[@]}" < "$WORK/account.sql" || fail "restore-account: nothing was changed (see above)"
  record RESTORED_ACCOUNT "$3 from $(basename "$1")"
  say "OK: the missing records of $3 are back"
}

# A safety dump of the current database before a restore, encrypted like every backup, kept on the server.
cmd_run_quiet_snapshot() {
  dump_database "$WORK/current.dump" || fail "could not save the current database before restoring"
  age -R "$RECIPIENT" -o "$LOCAL/before-restore-$(date +%Y%m%d%H%M).dump.age" "$WORK/current.dump" || fail "could not encrypt the safety dump"
  rm -f "$WORK/current.dump"
}

cmd_status() {
  echo "Backup key (public): $([[ -f $RECIPIENT ]] && echo present || echo MISSING)"
  echo "Private key on the server: $([[ -f $KEYFILE_ON_SERVER ]] && echo 'YES - copy it to a USB stick, then forget-key' || echo 'no (good)')"
  echo "NAS at $NAS: $(nas_ok && echo 'mounted and writable' || echo 'NOT MOUNTED')"
  echo "Newest on this server: $(ls -1t "$LOCAL"/tindahanmate-*.tar.age 2>/dev/null | head -1 || true)"
  echo "Recent results:"
  tail -n 8 "$STATUS" 2>/dev/null || echo "  (none yet)"
  systemctl --user list-timers 'tm-backup*' --no-pager 2>/dev/null | sed -n '1,4p' || true
}

cmd_list() {
  nas_ok || { echo "NAS not mounted at $NAS"; exit 1; }
  for d in daily monthly; do
    echo "== $d"
    ls -1sh "$NAS/$d" 2>/dev/null | grep tindahanmate || echo "  (none)"
  done
}

cmd_forget_key() {
  [[ -f $KEYFILE_ON_SERVER ]] || { echo "The private key is not on the server (good)."; exit 0; }
  read -rp "Have you copied the key to a USB stick AND a second safe place? Type yes: " ok
  [[ $ok == yes ]] || { echo "Not deleted."; exit 1; }
  shred -u "$KEYFILE_ON_SERVER" 2>/dev/null || rm -f "$KEYFILE_ON_SERVER"
  record KEY_REMOVED "private key deleted from the server"
  echo "Deleted. Backups still work (they only need the public key); opening one needs your USB copy."
}

cmd_offsite() {
  local remote
  remote=$(grep '^TM_OFFSITE=' "$ENV_FILE" 2>/dev/null | cut -d= -f2- || true)
  [[ -n $remote ]] || { echo "Offsite copy is off (set TM_OFFSITE in $ENV_FILE, see README)."; exit 0; }
  command -v rclone >/dev/null || { say "FAILED: rclone is not installed"; record OFFSITE_FAIL "rclone is not installed"; exit 1; }
  local newest
  newest=$(ls -1t "$LOCAL"/tindahanmate-*.tar.age 2>/dev/null | head -1 || true)
  [[ -n $newest ]] || { say "FAILED: no backup on the server yet"; record OFFSITE_FAIL "no backup on the server yet"; exit 1; }
  say "Copy $(basename "$newest") to $remote"
  # The file is already encrypted with the backup key: the offsite service only ever sees ciphertext.
  local name size_here size_there
  name=$(basename "$newest")
  size_here=$(stat -c %s "$newest")
  rclone copyto --retries 3 --low-level-retries 5 "$newest" "$remote/$name" \
    || { say "FAILED: offsite copy"; record OFFSITE_FAIL "copy to $remote failed"; exit 1; }
  size_there=$(rclone lsf --format s "$remote/$name" 2>/dev/null || true)
  [[ $size_there == "$size_here" ]] \
    || { say "FAILED: the offsite copy doesn't match"; record OFFSITE_FAIL "size check failed at $remote"; exit 1; }
  rclone lsf --files-only "$remote" 2>/dev/null | grep '^tindahanmate-.*\.tar\.age$' | sort -r | tail -n +$((KEEP_OFFSITE + 1)) \
    | while read -r old; do rclone deletefile "$remote/$old" || true; done
  record OFFSITE_OK "$(basename "$newest")"
  say "OK: $(basename "$newest") is offsite"
}

key_arg() { # finds --key KEYFILE in the arguments
  local prev=""
  for a in "$@"; do [[ $prev == --key ]] && { echo "$a"; return; }; prev=$a; done
  echo "Give --key <private key file, e.g. on the USB stick>" >&2; exit 2
}

case ${1:-} in
  run) cmd_run ;;
  verify) cmd_verify ;;
  status) cmd_status ;;
  list) cmd_list ;;
  forget-key) cmd_forget_key ;;
  offsite) cmd_offsite ;;
  restore-test) cmd_restore_test "${2:?file}" "$(key_arg "$@")" ;;
  restore-account)
    [[ " $* " == *" --yes "* ]] || { echo "This adds the backup's missing records to the live database. Add --yes if you mean it."; exit 2; }
    code=""; prev=""
    for a in "$@"; do [[ $prev == --business ]] && code=$a; prev=$a; done
    cmd_restore_account "${2:?file}" "$(key_arg "$@")" "$code" ;;
  restore)
    [[ " $* " == *" --yes-replace-live-data "* ]] || { echo "This replaces the live database. Add --yes-replace-live-data if you mean it."; exit 2; }
    cmd_restore "${2:?file}" "$(key_arg "$@")" ;;
  *) sed -n '2,14p' "$0"; exit 2 ;;
esac
