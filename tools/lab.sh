#!/usr/bin/env bash
# Starts the lab instance next to the demo: same images, its own database and volumes, no sample data.
# Evidence in it comes only from what is connected to it. Stop with 'tools/lab.sh down' (add -v to delete its data).
set -euo pipefail
cd "$(dirname "$0")/.."
[ -f .local/demo.env ] || { echo "lab: run 'make setup' first." >&2; exit 1; }
if [ ! -f .local/lab.env ]; then
  { echo "COVE_ENVIRONMENT=Demo"; echo "COVE_HTTP_PORT=8081"; echo "COVE_SAMPLE_DATA=false"; echo "COVE_SEED=seed-lab"; } > .local/lab.env
fi
compose() { docker compose -p cove-lab --env-file .local/lab.env "$@"; }
# 'tools/lab.sh door <lan-address> [port]' lets divers on the local network reach the lab without exposing the console:
# a small proxy on that address forwards only /divers/ to the lab. Plain HTTP, so use it on a trusted lab network only.
if [ "${1:-}" = door ]; then
  address="${2:?Give the LAN address of this machine, for example 192.168.1.20}"; doorport="${3:-8082}"
  labport="$(sed -n 's/^COVE_HTTP_PORT=//p' .local/lab.env)"
  mkdir -p .local/lab-door
  cat > .local/lab-door/default.conf <<CONF
server {
  listen ${address}:${doorport};
  client_max_body_size 64m;
  location /divers/ { proxy_pass http://127.0.0.1:${labport}; proxy_set_header Host \$host; }
  location / { return 404; }
}
CONF
  docker rm -f cove-lab-door >/dev/null 2>&1 || true
  docker run -d --name cove-lab-door --restart unless-stopped --network host \
    -v "$PWD/.local/lab-door/default.conf:/etc/nginx/conf.d/default.conf:ro" nginx:1.29-alpine >/dev/null
  echo "lab: divers on the network can reach COVE at http://${address}:${doorport} (diver paths only)."
  exit
fi
if [ $# -gt 0 ]; then compose "$@"; exit; fi
port="$(sed -n 's/^COVE_HTTP_PORT=//p' .local/lab.env)"
# COVE 0.1 kept its data in SQL Server and used RabbitMQ. 0.2 starts with an empty PostgreSQL database. The two old containers are
# removed because nothing uses them; their volumes stay until you delete them yourself.
if docker volume inspect cove-lab_cove-sql >/dev/null 2>&1; then
  echo "lab: the old SQL Server volume cove-lab_cove-sql is kept and no longer used. COVE 0.2 starts with an empty database."
fi
[ -s .local/secrets/postgres_password ] || { echo "lab: run 'make setup' again: COVE 0.2 needs a password for PostgreSQL." >&2; exit 1; }
compose up -d --build --quiet-pull --remove-orphans 2>&1 | grep -Ev '^\s*$|Container|Network|Volume|Image|Building|Built|^#|resolving' || true
for i in $(seq 1 150); do
  if curl -fsS -m 3 "http://127.0.0.1:${port}/health/ready" >/dev/null 2>&1; then break; fi
  [ "$i" = 150 ] && { echo "lab: the API did not become ready. See 'tools/lab.sh logs api migrate seed'." >&2; exit 1; }
  sleep 1
done
echo "lab: ready at http://127.0.0.1:${port}/ (no sample data)."
# Nobody can sign in to a new lab, or to one from before 0.3, until its root administrator is made in the browser.
if curl -fsS -m 5 "http://127.0.0.1:${port}/auth/options" | grep -q '"setup":"required"'; then
  echo "lab: open that address to make the root administrator. The page asks for a setup code; this command prints one:"
  echo "  tools/lab.sh exec -T api dotnet /app/api/Cove.Api.dll setup-code"
fi
