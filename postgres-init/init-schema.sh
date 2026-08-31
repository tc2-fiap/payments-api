#!/bin/bash
# Standalone-compose equivalent of the schema/role slice this service owns
# in orchestration's cluster init script — same shape, one service only.
set -euo pipefail

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<-EOSQL
  CREATE SCHEMA IF NOT EXISTS payments;
  CREATE ROLE payments_role LOGIN PASSWORD '$PAYMENTS_DB_PASSWORD';
  ALTER ROLE payments_role SET search_path TO payments;
  GRANT USAGE, CREATE ON SCHEMA payments TO payments_role;
  GRANT ALL PRIVILEGES ON ALL TABLES IN SCHEMA payments TO payments_role;
  ALTER DEFAULT PRIVILEGES IN SCHEMA payments GRANT ALL PRIVILEGES ON TABLES TO payments_role;
  ALTER DEFAULT PRIVILEGES IN SCHEMA payments GRANT ALL PRIVILEGES ON SEQUENCES TO payments_role;
EOSQL
