#!/bin/bash
# Prepares the package's own PostgreSQL for COVE: the database, the group roles cove_app and cove_reporting, and the
# two logins cove_migrator (changes the tables, owns them) and cove_service (runs COVE, may only do what cove_app may).
# The same result as the block of SQL in docs/operations/database.md. Safe to run again: it creates what
# is missing and gives the logins the passwords in ./secrets.
# With several machines also: the login cove_replica, which may copy the whole database and nothing else, and the list of
# machines that may connect. The list is outside the database 'cove', so a restore leaves it alone.
# Runs inside the PostgreSQL image, before the database update.
set -euo pipefail
secrets="${COVE_SECRETS:-/run/secrets}"
# psql takes the password from the environment. On its command line anyone on the host could read it in 'ps'.
export PGHOST="${COVE_DB_HOST:-db}" PGUSER=postgres PGDATABASE=postgres PGCONNECT_TIMEOUT=10 PGPASSWORD
export PGOPTIONS='-c password_encryption=scram-sha-256 -c client_min_messages=warning'
PGPASSWORD="$(cat "$secrets/postgres_password")"

psql -X -q -v ON_ERROR_STOP=1 >/dev/null <<'SQL'
SELECT format('CREATE ROLE %I', r) FROM unnest(ARRAY['cove_app', 'cove_reporting', 'cove_migrator', 'cove_service']) r
  WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = r) \gexec
ALTER ROLE cove_app NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
ALTER ROLE cove_reporting NOLOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
ALTER ROLE cove_migrator LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
ALTER ROLE cove_service LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION NOBYPASSRLS;
GRANT cove_app TO cove_service;
SELECT $$CREATE DATABASE cove OWNER cove_migrator ENCODING 'UTF8' TEMPLATE template0$$ WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'cove') \gexec
-- A login may give itself defaults (default_transaction_read_only, statement_timeout), and they outlive its password. A machine
-- that was broken into could stop COVE everywhere with them. COVE uses none, so none stays.
SELECT format('ALTER ROLE %I%s RESET ALL', r.rolname, CASE WHEN d.oid IS NULL THEN '' ELSE format(' IN DATABASE %I', d.datname) END)
  FROM pg_db_role_setting s JOIN pg_roles r ON r.oid = s.setrole LEFT JOIN pg_database d ON d.oid = s.setdatabase
  WHERE r.rolname IN ('cove_migrator', 'cove_service', 'cove_replica') \gexec
REVOKE ALL ON DATABASE cove FROM PUBLIC;
GRANT CONNECT ON DATABASE cove TO cove_app, cove_reporting;
SQL

if [ -s "$secrets/cove_replica_password" ]; then
  psql -X -q -v ON_ERROR_STOP=1 >/dev/null <<'SQL'
SELECT 'CREATE ROLE cove_replica' WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'cove_replica') \gexec
ALTER ROLE cove_replica LOGIN REPLICATION NOSUPERUSER NOCREATEDB NOCREATEROLE NOBYPASSRLS;
CREATE TABLE IF NOT EXISTS cove_machines (address inet PRIMARY KEY, invited timestamptz NOT NULL DEFAULT now());
-- What a machine with a database answered when the main database last asked it (dbshare.sh). The standby reads it in its copy.
ALTER TABLE cove_machines ADD COLUMN IF NOT EXISTS asked text;
SQL
fi

set_password() { # login, secret file, database it can open
  local wanted has
  wanted="$(cat "$secrets/$2")"
  has="$(psql -X -q -A -t -c "SELECT count(*) FROM pg_authid WHERE rolname = '$1' AND rolpassword LIKE 'SCRAM-SHA-256\$%'")"
  if [ "$has" = 1 ] && PGPASSWORD="$wanted" psql -X -q -U "$1" -d "${3:-cove}" -c 'SELECT 1' >/dev/null 2>&1; then return 0; fi
  # \password turns the password into its SCRAM form here, in this container: the server and its log never see the
  # password itself. It asks twice. 'setsid' makes it read the answers from standard input, never from a terminal.
  printf '%s\n%s\n' "$wanted" "$wanted" | setsid -w psql -X -q -v ON_ERROR_STOP=1 -c "\\password $1" >/dev/null 2>&1 \
    || { echo "dbsetup: could not set the password of $1" >&2; exit 1; }
  PGPASSWORD="$wanted" psql -X -q -U "$1" -d "${3:-cove}" -c 'SELECT 1' >/dev/null \
    || { echo "dbsetup: $1 cannot sign in with its new password" >&2; exit 1; }
}
set_password cove_migrator cove_migrator_password
set_password cove_service cove_db_password
[ ! -s "$secrets/cove_replica_password" ] || set_password cove_replica cove_replica_password postgres
echo "dbsetup: the database and its two logins are ready"
