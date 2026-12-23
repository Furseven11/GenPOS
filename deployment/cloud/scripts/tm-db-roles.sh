#!/usr/bin/env bash
# Sets up the database logins, their passwords (from .env) and their rights. Run AS fursevenpos; install.sh and a restore
# call it, and running it again is safe. See db-roles.sql for who may do what.
set -euo pipefail
DATA=${TM_DATA:-/srv/tindahanmate}
ENV_FILE=$DATA/.env
PG=${TM_PG_CONTAINER:-tm-postgres}
export DOCKER_HOST=${DOCKER_HOST:-unix://${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/docker.sock}
value() { grep "^$1=" "$ENV_FILE" | tail -n1 | cut -d= -f2-; }

{
  cat "$(dirname "${BASH_SOURCE[0]}")/../db-roles.sql"
  for pair in tm_migrate:DB_MIGRATE_PASSWORD tm_api:DB_API_PASSWORD tm_portal:DB_PORTAL_PASSWORD tm_support:DB_SUPPORT_PASSWORD \
    tm_provider:DB_PROVIDER_PASSWORD tm_visit:DB_VISIT_PASSWORD; do
    password=$(value "${pair#*:}")
    [[ $password =~ ^[A-Za-z0-9]{24,}$ ]] || { echo "${pair#*:} in $ENV_FILE is missing or has other characters than letters and digits." >&2; exit 1; }
    echo "ALTER ROLE ${pair%%:*} PASSWORD '$password';"
  done
} | docker exec -i "$PG" psql -q -v ON_ERROR_STOP=1 --single-transaction -U "$(value POSTGRES_USER)" -d tindahanmate >/dev/null
echo "Database logins and rights are set."
