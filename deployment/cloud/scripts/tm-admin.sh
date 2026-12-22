#!/usr/bin/env bash
# Admin commands of the Cloud API, run AS fursevenpos. Examples:
#   tm-admin.sh activation-code create --kind link-business --hours 24 --note "Store 1 PC"
#   tm-admin.sh device list | tm-admin.sh device revoke <device-id> --reason lost
#   tm-admin.sh sync status | tm-admin.sh sync parked | tm-admin.sh sync retry-parked
#   tm-admin.sh portal-user create --tenant CODE --email you@example.com --name "Owner"   (portal sign-in, Step 2)
#   tm-admin.sh portal-user reset --email you@example.com | tm-admin.sh portal-user list
set -euo pipefail
export DOCKER_HOST=${DOCKER_HOST:-unix://$XDG_RUNTIME_DIR/docker.sock}
if [[ ${1:-} == portal-user ]]; then
  exec docker exec -i tm-portal dotnet UniversalPOS.Admin.dll admin "$@"
fi
exec docker exec -i tm-api dotnet UniversalPOS.Cloud.Api.dll admin "$@"
