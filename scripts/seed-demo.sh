#!/usr/bin/env bash
# Loads the dashboard demo dataset into the target database and mirrors it into the shadow database.
# Usage: PGHOST=localhost PGUSER=postgres PGPASSWORD=postgres ./scripts/seed-demo.sh [target_db] [shadow_db]
set -euo pipefail

TARGET_DB="${1:-target_db}"
SHADOW_DB="${2:-shadow_db}"
SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

psql -v ON_ERROR_STOP=1 -d "$TARGET_DB" -c "CREATE EXTENSION IF NOT EXISTS hypopg"
psql -v ON_ERROR_STOP=1 -q -d "$TARGET_DB" -f "$SCRIPT_DIR/demo/seed-demo.sql"
"$SCRIPT_DIR/clone-target-to-shadow.sh" "$TARGET_DB" "$SHADOW_DB"
