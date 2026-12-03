#!/usr/bin/env bash
# Creates the QueryMind databases and enables HypoPG + pg_stat_statements in each of them.
# POSTGRES_DB (default: target_db) is the database under analysis; SHADOW_DB is the isolated copy
# where recommended indexes are physically built and benchmarked.
set -euo pipefail

SHADOW_DB="${SHADOW_DB:-shadow_db}"

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname postgres <<SQL
SELECT 'CREATE DATABASE "${SHADOW_DB}"'
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = '${SHADOW_DB}')\gexec
SQL

for db in template1 "$POSTGRES_DB" "$SHADOW_DB"; do
  psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$db" <<'SQL'
CREATE EXTENSION IF NOT EXISTS hypopg;
CREATE EXTENSION IF NOT EXISTS pg_stat_statements;
SQL
done
