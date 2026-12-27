#!/usr/bin/env bash
# The part of "provider portal on the office network" that runs AS fursevenpos. You don't start it yourself:
# 06-provider-lan.sh (sudo) and install.sh do.
#   start    make the certificate if needed, open https://<LAN_BIND>:5443, check that it answers
#   stop     close that address; http://localhost:5084 through SSH stays
#   cert     only make sure there is a certificate for this address
#   cut      end every open connection (sign-ins stay valid), so a device just removed is out at once
#   renew    make a new certificate (every PC then needs the new trust line), restart if switched on
set -euo pipefail

DATA=${TM_DATA:-/srv/tindahanmate}
APP=${TM_APP:-$DATA/app}
ENV_FILE=$DATA/.env
CLOUD=$APP/deployment/cloud
CERT=$DATA/provider-lan.crt          # a copy without the key, for checks and for the PCs
IMAGE=tindahanmate/provider:local
DAYS=825
export DOCKER_HOST=${DOCKER_HOST:-unix://${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/docker.sock}
[[ $(id -un) == fursevenpos || ${TM_TEST:-0} == 1 ]] || { echo "Run as fursevenpos (or use: sudo tm-admin-portal)."; exit 1; }
umask 077

LAN=$(grep '^LAN_BIND=' "$ENV_FILE" | tail -n1 | cut -d= -f2)
[[ $LAN =~ ^(10|192\.168|172\.(1[6-9]|2[0-9]|3[01]))\.[0-9.]+$ ]] \
  || { echo "LAN_BIND in $ENV_FILE must be the server's own office address (it is '$LAN')."; exit 1; }

is_on() { grep -q '^PROVIDER_LAN=on$' "$ENV_FILE"; }

switch() { # on | off
  sed -i '/^PROVIDER_LAN=/d' "$ENV_FILE"
  [[ -z $(tail -c1 "$ENV_FILE") ]] || echo >> "$ENV_FILE"
  echo "PROVIDER_LAN=$1" >> "$ENV_FILE"
}

# Only tm-provider is started again. The database, API and owner portal go on.
apply() {
  local files=(-f "$CLOUD/docker-compose.yml")
  if is_on; then files+=(-f "$CLOUD/docker-compose.provider-lan.yml"); fi
  docker compose --env-file "$ENV_FILE" "${files[@]}" up -d --no-build --no-deps tm-provider
}

in_keys() { docker run --rm -i --network none --entrypoint sh -v tm-provider-keys:/keys "$IMAGE" -c "$1"; }

make_cert() {
  local work
  work=$(mktemp -d)
  # A certificate for this one address that can't vouch for any other site (CA:FALSE), so trusting it on a PC gives away nothing else.
  openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:prime256v1 -nodes -sha256 -days "$DAYS" \
    -subj "/CN=TindahanMate admin portal" -addext "subjectAltName=IP:$LAN" -addext "basicConstraints=critical,CA:FALSE" \
    -addext "keyUsage=critical,digitalSignature" -addext "extendedKeyUsage=serverAuth" \
    -keyout "$work/key" -out "$work/crt" 2>/dev/null
  # The key lives on the provider portal's own volume, readable by the website's user only.
  if ! in_keys 'umask 077; cat > /keys/lan.key' < "$work/key" || ! in_keys 'umask 077; cat > /keys/lan.crt' < "$work/crt"; then
    rm -rf "$work"; echo "The certificate could not be saved."; return 1
  fi
  cp "$work/crt" "$CERT"
  rm -rf "$work"
  echo "New certificate made, good for $DAYS days."
}

ensure_cert() {
  if in_keys 'test -s /keys/lan.key && cat /keys/lan.crt' > "$CERT.now" 2>/dev/null \
    && openssl x509 -in "$CERT.now" -noout -checkend 0 >/dev/null 2>&1 \
    && openssl x509 -in "$CERT.now" -noout -checkip "$LAN" | grep -q 'does match'; then
    mv "$CERT.now" "$CERT"
  else
    rm -f "$CERT.now"
    make_cert
  fi
}

wait_for() { # an address, and what curl needs for it; gives up after a minute
  local end=$((SECONDS + 60))
  while ((SECONDS < end)); do
    if curl -fsS --noproxy '*' -m 5 -o /dev/null "$@" 2>/dev/null; then return 0; fi
    sleep 1
  done
  return 1
}

start() {
  ensure_cert
  switch on
  if apply && wait_for --cacert "$CERT" "https://$LAN:5443/health"; then return 0; fi
  echo "The portal did not answer on https://$LAN:5443. Closing it again; the way through SSH stays as it was." >&2
  echo "If the lines below speak of a certificate: sudo tm-admin-portal renew, then on." >&2
  docker logs --tail 15 tm-provider >&2 || true
  switch off
  apply
  return 1
}

case ${1:-} in
  start) start ;;
  stop)
    switch off
    apply
    wait_for http://localhost:5084/health || { echo "The provider portal does not answer; see: docker logs tm-provider" >&2; exit 1; } ;;
  cert) ensure_cert ;;
  cut)
    if is_on; then docker restart tm-provider >/dev/null; wait_for --cacert "$CERT" "https://$LAN:5443/health"; fi ;;
  renew)
    make_cert
    if is_on; then docker restart tm-provider >/dev/null; wait_for --cacert "$CERT" "https://$LAN:5443/health"; fi ;;
  *) sed -n '2,8p' "$0" | cut -c3-; exit 1 ;;
esac
