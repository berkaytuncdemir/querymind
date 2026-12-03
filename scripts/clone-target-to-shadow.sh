#!/usr/bin/env bash
# Refreshes the shadow database with a full copy of the target database (schema + data).
# Usage: PGHOST=localhost PGUSER=postgres PGPASSWORD=postgres ./scripts/clone-target-to-shadow.sh [target_db] [shadow_db]
set -euo pipefail

TARGET_DB="${1:-target_db}"
SHADOW_DB="${2:-shadow_db}"

if [[ "$TARGET_DB" == "$SHADOW_DB" ]]; then
  echo "Target and shadow databases must differ." >&2
  exit 1
fi

psql -v ON_ERROR_STOP=1 -d postgres -c "DROP DATABASE IF EXISTS \"$SHADOW_DB\" WITH (FORCE)"
psql -v ON_ERROR_STOP=1 -d postgres -c "CREATE DATABASE \"$SHADOW_DB\""
pg_dump --format=custom --no-owner --no-privileges "$TARGET_DB" \
  | pg_restore --no-owner --no-privileges --exit-on-error -d "$SHADOW_DB"
psql -v ON_ERROR_STOP=1 -d "$SHADOW_DB" -c "ANALYZE"
echo "Shadow database '$SHADOW_DB' now mirrors '$TARGET_DB'."
