#!/usr/bin/env bash
# The Beta copy of the server (docs/BETA.md): its own code folder, database, keys, addresses and tunnel. Nothing here touches
# the live server's containers, volumes, files or settings. Run AS fursevenpos (not root):
#   sudo machinectl shell fursevenpos@ /bin/bash -lc 'BRANCH=<branch> bash /srv/tindahanmate/beta/app/deployment/cloud/scripts/tm-beta.sh install'
# First time, clone the repo first (as fursevenpos):
#   git clone https://github.com/Furseven11/GenPOS.git /srv/tindahanmate/beta/app
# Commands:
#   install              install, or update to BRANCH (default: main)
#   token                paste the Cloudflare token of the Beta tunnel (asked for, not shown)
#   status               what runs, and does it answer
#   admin ...            the same commands as tm-admin.sh, on the Beta copy
#   logs [part]          last lines of api, portal, provider, postgres, edge or tunnel
#   stop | start         switch the Beta copy off or on (its data stays)
#   reset                delete ALL Beta server data and start empty (asks first)
set -euo pipefail

LIVE=${TM_LIVE_DATA:-/srv/tindahanmate}
DATA=${TM_BETA_DATA:-$LIVE/beta}
APP=$DATA/app
ENV_FILE=$DATA/.env
CLOUD=$APP/deployment/cloud
SITE=https://pos-beta.fourseventechnology.com
export TM_DATA=$DATA TM_PG_CONTAINER=tm-beta-postgres
export DOCKER_HOST=${DOCKER_HOST:-unix://${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/docker.sock}
umask 077

[[ $(id -un) == fursevenpos || ${TM_TEST:-0} == 1 ]] || { echo "Run as fursevenpos (see the first lines of this script)."; exit 1; }
[[ $(realpath -m "$DATA") != $(realpath -m "$LIVE") ]] || { echo "The Beta folder must not be the live folder."; exit 1; }

value() { { grep "^$1=" "$2" 2>/dev/null || true; } | tail -n1 | cut -d= -f2-; }

# The same token on both would send live visitors to the Beta copy: Cloudflare shares a tunnel's traffic between its ends.
check_token() {
  local beta live
  beta=$(value CLOUDFLARE_TUNNEL_TOKEN "$ENV_FILE"); live=$(value CLOUDFLARE_TUNNEL_TOKEN "$LIVE/.env")
  if [[ -n $beta && $beta == "$live" ]]; then
    echo "STOPPED: this is the live server's tunnel token. Make a second tunnel in Cloudflare for Beta and use its token." >&2
    return 1
  fi
}

compose() {
  local args=(--env-file "$ENV_FILE" -p tindahanmate-beta -f "$CLOUD/docker-compose.yml" -f "$CLOUD/docker-compose.beta.yml")
  [[ -z $(value CLOUDFLARE_TUNNEL_TOKEN "$ENV_FILE") ]] || args+=(--profile internet)
  docker compose "${args[@]}" "$@"
}

# Last look before anything starts: no part may carry a live name.
check_names() {
  local names
  names=$(compose --profile tools --profile internet config | sed -nE 's/^ *(container_name|name): *//p' | sort -u)
  if grep -E '^tm-' <<<"$names" | grep -qv '^tm-beta-'; then
    echo "STOPPED: these parts still have a live name: $(grep -E '^tm-' <<<"$names" | grep -v '^tm-beta-' | tr '\n' ' ')" >&2
    return 1
  fi
}

need_install() { [[ -f $ENV_FILE ]] || { echo "The Beta copy is not installed yet: tm-beta.sh install"; exit 1; }; }

answers() { curl -fsS -m 10 "$1" >/dev/null 2>&1; }

status() {
  need_install
  docker ps -a --filter name=^tm-beta- --format 'table {{.Names}}\t{{.Status}}'
  answers http://127.0.0.1:5182/api/health && echo "API answers." || echo "API does NOT answer."
  answers http://127.0.0.1:5183/health && echo "Portal answers." || echo "Portal does NOT answer."
  if [[ -z $(value CLOUDFLARE_TUNNEL_TOKEN "$ENV_FILE") ]]; then
    echo "Internet address: off (no tunnel token yet: tm-beta.sh token)."
  elif answers "$SITE/api/health"; then
    echo "Internet address answers: $SITE"
  else
    echo "Internet address does NOT answer: $SITE"
  fi
}

install_beta() {
  export BRANCH=${BRANCH:-main}
  if [[ ${TM_CODE_READY:-0} != 1 ]]; then
    echo "== Code ($BRANCH)"
    git -C "$APP" fetch --quiet origin
    git -C "$APP" checkout --quiet "$BRANCH"
    git -C "$APP" pull --quiet --ff-only origin "$BRANCH"
    # Go on with the version just downloaded.
    TM_CODE_READY=1 exec bash "$CLOUD/scripts/tm-beta.sh" install
  fi
  echo "Version: $(git -C "$APP" log -1 --format='%h %s')"
  check_token

  if [[ ${TM_IMAGES_READY:-0} != 1 ]]; then
    echo "== Images (some minutes)"
    for part in api portal provider; do
      version=()
      if [[ $part == portal ]]; then version=(--build-arg "TM_VERSION=$(git -C "$APP" log -1 --format='%cs %h')"); fi
      docker build -q -t "tindahanmate/$part:beta" "${version[@]}" -f "$CLOUD/$part.Dockerfile" "$APP" >/dev/null
    done
  fi

  if [[ ! -f $ENV_FILE ]]; then
    echo "== First install: creating $ENV_FILE (mode 600)"
    local pem
    pem=$(docker run --rm tindahanmate/api:beta admin signing-key generate | awk 'NF{printf "%s\\n", $0}')
    {
      echo "# The Beta copy's own passwords and keys (docs/BETA.md). Nothing here is shared with the live server."
      echo "LAN_BIND=127.0.0.1"
      echo "POSTGRES_USER=tindahanmate"
      echo "POSTGRES_PASSWORD=$(openssl rand -hex 24)"
      echo "DEVICE_TOKEN_SIGNING_KEY_PEM=\"$pem\""
      echo "PORTAL_REQUIRE_HTTPS=true"
      echo "CLOUDFLARE_TUNNEL_TOKEN="
    } > "$ENV_FILE"
  fi
  for name in DB_MIGRATE_PASSWORD DB_API_PASSWORD DB_PORTAL_PASSWORD DB_SUPPORT_PASSWORD DB_PROVIDER_PASSWORD DB_VISIT_PASSWORD; do
    grep -q "^$name=.\+" "$ENV_FILE" || echo "$name=$(openssl rand -hex 24)" >> "$ENV_FILE"
  done
  install -d -m 755 "$DATA/updates" "$DATA/status"
  check_names

  echo "== Database"
  compose up -d --no-build --wait tm-postgres
  compose stop tm-api tm-portal tm-provider >/dev/null 2>&1 || true   # nothing reads or writes while the tables change
  bash "$CLOUD/scripts/tm-db-roles.sh"
  echo "(On a first install a few red lines about __ef_migrations_history are normal: the tables do not exist yet.)"
  compose run --rm -T tm-migrate
  bash "$CLOUD/scripts/tm-db-roles.sh"   # again: rights on the tables the update added

  echo "== Start"
  compose up -d --no-build
  for _ in $(seq 1 30); do
    if answers http://127.0.0.1:5182/api/health && answers http://127.0.0.1:5183/health; then break; fi
    sleep 2
  done
  status
  answers http://127.0.0.1:5182/api/health || { compose logs --tail 40 tm-api; exit 1; }
}

save_token() {
  need_install
  local token kept
  read -rsp "Token of the Beta tunnel (it is not shown while you paste): " token; echo
  [[ $token =~ ^[A-Za-z0-9+/=_-]{40,}$ ]] || { echo "That does not look like a tunnel token. Nothing was changed."; exit 1; }
  kept=$(value CLOUDFLARE_TUNNEL_TOKEN "$ENV_FILE")
  sed -i '/^CLOUDFLARE_TUNNEL_TOKEN=/d' "$ENV_FILE"
  echo "CLOUDFLARE_TUNNEL_TOKEN=$token" >> "$ENV_FILE"
  if ! check_token; then
    sed -i '/^CLOUDFLARE_TUNNEL_TOKEN=/d' "$ENV_FILE"
    echo "CLOUDFLARE_TUNNEL_TOKEN=$kept" >> "$ENV_FILE"
    exit 1
  fi
  check_names
  compose up -d --no-build
  echo "Saved. Check in a minute with: tm-beta.sh status"
}

reset_beta() {
  need_install
  check_names
  echo "This deletes the Beta server's records, sign-ins and logs. The live server and the devices are not touched."
  read -rp "Type DELETE BETA to go on: " answer
  [[ $answer == "DELETE BETA" ]] || { echo "Nothing was deleted."; exit 1; }
  compose --profile tools down --volumes
  echo "Deleted. Start again with: tm-beta.sh install"
}

command=${1:-help}; shift || true
case $command in
  install) install_beta ;;
  token) save_token ;;
  status) status ;;
  admin)
    need_install
    service=tm-admin
    [[ ${1:-} == portal-user ]] && service=tm-portal-admin
    [[ ${1:-} == provider-user ]] && service=tm-provider-admin
    compose run --rm -T "$service" admin "$@" ;;
  logs)
    [[ ${1:-api} =~ ^(api|portal|provider|postgres|edge|tunnel)$ ]] || { echo "logs api|portal|provider|postgres|edge|tunnel"; exit 1; }
    docker logs --tail 60 "tm-beta-${1:-api}" ;;
  stop) need_install; check_names; compose stop ;;
  start) need_install; check_token; check_names; compose up -d --no-build ;;
  reset) reset_beta ;;
  *) sed -n '2,16p' "$0" | cut -c3- ;;
esac
