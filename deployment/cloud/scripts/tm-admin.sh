#!/usr/bin/env bash
# Admin commands of the Cloud API, run AS fursevenpos. Examples:
#   tm-admin.sh activation-code create --kind link-business --hours 24 --note "Store 1 PC"
#   tm-admin.sh device list | tm-admin.sh device revoke <device-id> --reason lost
#   tm-admin.sh sync status | tm-admin.sh sync parked | tm-admin.sh sync retry-parked
#   tm-admin.sh portal-user create --tenant CODE --email you@example.com --name "Owner"   (portal sign-in, Step 2)
#   tm-admin.sh portal-user reset --email you@example.com | tm-admin.sh portal-user list
#   tm-admin.sh provider-user create --email you@example.com --name "Your name"   (your own provider portal sign-in)
#   tm-admin.sh provider-user reset|disable --email you@example.com | tm-admin.sh provider-user list
#   tm-admin.sh account list | tm-admin.sh account extend --email owner@example.com --days 15
#   tm-admin.sh account set-plan --business CODE --plan PAID [--days 365] | tm-admin.sh account suspend|resume --business CODE
#   tm-admin.sh plan list | tm-admin.sh plan set TRIAL --days 45
set -euo pipefail
export DOCKER_HOST=${DOCKER_HOST:-unix://$XDG_RUNTIME_DIR/docker.sock}
DATA=${TM_DATA:-/srv/tindahanmate}
COMPOSE=(docker compose --env-file "$DATA/.env" -f "$DATA/app/deployment/cloud/docker-compose.yml")
# Each command runs in its own container with the login that sees every account, and is written to the audit log.
service=tm-admin
[[ ${1:-} == portal-user ]] && service=tm-portal-admin
[[ ${1:-} == provider-user ]] && service=tm-provider-admin
exec "${COMPOSE[@]}" run --rm -T "$service" admin "$@"
