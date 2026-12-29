#!/usr/bin/env bash
# Install or update the TindahanMate cloud. Run AS fursevenpos (not root):
#   sudo machinectl shell fursevenpos@ /bin/bash -lc 'bash /srv/tindahanmate/app/deployment/cloud/scripts/install.sh <LAN-IP>'
# First time, clone the repo first (as fursevenpos):
#   git clone https://github.com/Furseven11/GenPOS.git /srv/tindahanmate/app
# The .env with the database password and token signing key is made on first install, mode 600, never in git.
set -euo pipefail

DATA=/srv/tindahanmate
APP=$DATA/app
ENV_FILE=$DATA/.env
COMPOSE=(docker compose --env-file "$ENV_FILE" -f "$APP/deployment/cloud/docker-compose.yml")
# Step 4: the internet front starts only when the tunnel token is in .env.
if grep -q '^CLOUDFLARE_TUNNEL_TOKEN=.\+' "$ENV_FILE" 2>/dev/null; then
  COMPOSE+=(--profile internet)
fi
# The provider portal on the office network too, once 06-provider-lan.sh switched it on.
if grep -q '^PROVIDER_LAN=on$' "$ENV_FILE" 2>/dev/null; then
  COMPOSE+=(-f "$APP/deployment/cloud/docker-compose.provider-lan.yml")
fi
export DOCKER_HOST=${DOCKER_HOST:-unix://$XDG_RUNTIME_DIR/docker.sock}

[[ $(id -un) == fursevenpos ]] || { echo "Run as fursevenpos (see the first lines of this script)."; exit 1; }
umask 077

export BRANCH=${BRANCH:-main}
if [[ ${TM_CODE_READY:-0} != 1 ]]; then
  echo "== Code"
  git -C "$APP" fetch --quiet origin
  git -C "$APP" checkout --quiet "$BRANCH"
  git -C "$APP" pull --quiet --ff-only origin "$BRANCH"
  # Go on with the version just downloaded: an update may add steps to this script.
  TM_CODE_READY=1 exec bash "$APP/deployment/cloud/scripts/install.sh" "$@"
fi
echo "Version: $(git -C "$APP" log -1 --format='%h %s')"

echo "== Image"
docker build -q -t tindahanmate/api:local -f "$APP/deployment/cloud/api.Dockerfile" "$APP" >/dev/null
docker build -q -t tindahanmate/portal:local --build-arg "TM_VERSION=$(git -C "$APP" log -1 --format='%cs %h')" -f "$APP/deployment/cloud/portal.Dockerfile" "$APP" >/dev/null
docker build -q -t tindahanmate/provider:local -f "$APP/deployment/cloud/provider.Dockerfile" "$APP" >/dev/null

if [[ ! -f $ENV_FILE ]]; then
  LAN=${1:?First install: give the server LAN IP, e.g. install.sh 192.168.1.78}
  echo "== First install: creating $ENV_FILE (mode 600)"
  PEM=$(docker run --rm tindahanmate/api:local admin signing-key generate | awk 'NF{printf "%s\\n", $0}')
  {
    echo "LAN_BIND=$LAN"
    echo "POSTGRES_USER=tindahanmate"
    echo "POSTGRES_PASSWORD=$(openssl rand -hex 24)"
    echo "DEVICE_TOKEN_SIGNING_KEY_PEM=\"$PEM\""
  } > "$ENV_FILE"
  chmod 600 "$ENV_FILE"
fi

# One database login per part (Sprint 11). Added here for servers installed before it.
[[ -z $(tail -c1 "$ENV_FILE") ]] || echo >> "$ENV_FILE"
for name in DB_MIGRATE_PASSWORD DB_API_PASSWORD DB_PORTAL_PASSWORD DB_SUPPORT_PASSWORD DB_PROVIDER_PASSWORD DB_VISIT_PASSWORD; do
  grep -q "^$name=.\+" "$ENV_FILE" || echo "$name=$(openssl rand -hex 24)" >> "$ENV_FILE"
done

# Update files served at /updates (Step 4) and the backup results shown on the portal; neither holds secrets.
install -d -m 755 "$DATA/updates" "$DATA/status"

echo "== Database"
"${COMPOSE[@]}" up -d --no-build --wait tm-postgres
# If a step below fails, the version that ran before goes on: each update of the tables is applied whole or not at all, and
# only adds to them, so the old containers still fit.
back_to_work() {
  local code=$?
  trap - EXIT
  if ((code != 0)); then
    echo "== The update FAILED (see the error above). Starting the version that ran before; no records were lost." >&2
    docker start tm-api tm-portal >&2 || true
    if docker inspect tm-provider >/dev/null 2>&1; then docker start tm-provider >&2 || true; fi
  fi
  exit "$code"
}
trap back_to_work EXIT
"${COMPOSE[@]}" stop tm-api tm-portal tm-provider >/dev/null 2>&1 || true   # nothing reads or writes while the tables change
bash "$APP/deployment/cloud/scripts/tm-db-roles.sh"
"${COMPOSE[@]}" run --rm -T tm-migrate
bash "$APP/deployment/cloud/scripts/tm-db-roles.sh"   # again: rights on the tables the update added

echo "== Start"
if grep -q '^PROVIDER_LAN=on$' "$ENV_FILE"; then bash "$APP/deployment/cloud/scripts/tm-provider-lan.sh" cert; fi
"${COMPOSE[@]}" up -d --no-build
trap - EXIT

echo "== Server check (tm-watch.sh)"
install -d "$HOME/.config/systemd/user"
cp "$APP"/deployment/cloud/systemd/tm-*.{service,timer} "$HOME/.config/systemd/user/"
chmod +x "$APP"/deployment/cloud/scripts/tm-*.sh
systemctl --user daemon-reload
systemctl --user enable --now tm-watch.timer >/dev/null

# Nightly backups (after 04-nas-backup-mount.sh has made the key and the NAS mount).
if [[ -f $DATA/backup-recipient.txt ]]; then
  echo "== Backup timers"
  systemctl --user enable --now tm-backup.timer tm-backup-verify.timer >/dev/null
  if grep -q '^TM_OFFSITE=.\+' "$ENV_FILE"; then
    systemctl --user enable --now tm-backup-offsite.timer >/dev/null
  fi
  systemctl --user list-timers 'tm-backup*' --no-pager | sed -n '1,3p'
else
  echo "(No backups yet: run 04-nas-backup-mount.sh with sudo, then install.sh again.)"
fi
LAN=$(grep '^LAN_BIND=' "$ENV_FILE" | cut -d= -f2)
for i in $(seq 1 30); do
  if curl -fsS "http://$LAN:5082/api/health" >/dev/null 2>&1; then
    echo "API is up: http://$LAN:5082/api/health"
    echo "Portal:    http://$LAN:5083/  (first owner: tm-admin.sh portal-user create ...)"
    curl -fsS --retry 10 --retry-delay 2 --retry-all-errors "http://localhost:5084/health" >/dev/null 2>&1 \
      || echo "WARNING: the provider portal did not answer; see: docker logs --tail 40 tm-provider"
    if grep -q '^PROVIDER_LAN=on$' "$ENV_FILE"; then echo "Provider:  https://$LAN:5443/ for the PCs in 'sudo tm-admin-portal list'"; fi
    echo "Provider:  http://localhost:5084/ through SSH (README \"Provider portal\"; first sign-in: tm-admin.sh provider-user create ...)"
    "${COMPOSE[@]}" ps
    bash "$APP/deployment/cloud/scripts/tm-watch.sh" status
    exit 0
  fi
  sleep 2
done
echo "API did not answer. Logs:"; "${COMPOSE[@]}" logs --tail 50 tm-api; exit 1
