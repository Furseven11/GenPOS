#!/usr/bin/env bash
# Admin commands of the Cloud API, run AS tmpos. Examples:
#   tm-admin.sh activation-code create --kind link-business --hours 24 --note "Store 1 PC"
#   tm-admin.sh device list | tm-admin.sh device revoke <device-id> --reason lost
#   tm-admin.sh sync status | tm-admin.sh sync parked | tm-admin.sh sync retry-parked
set -euo pipefail
export DOCKER_HOST=${DOCKER_HOST:-unix://$XDG_RUNTIME_DIR/docker.sock}
exec docker exec -i tm-api dotnet UniversalPOS.Cloud.Api.dll admin "$@"
