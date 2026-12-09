#!/usr/bin/env bash
# P0-014, DL-127: is the LOCAL DEVELOPMENT environment healthy? Checks the compose services, every database login, pending migrations,
# each host's settings, access control and the seed's roles, and the API if it is running. Changes nothing.
# Usage: scripts/local-health.sh [sqlserver|postgres]  (default: sqlserver)
set -uo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
engine="${1:-sqlserver}"
case "$engine" in
  sqlserver) provider=SqlServer; password_key=MSSQL_SA_PASSWORD ;;
  postgres) provider=PostgreSql; password_key=POSTGRES_PASSWORD ;;
  *) echo "Usage: scripts/local-health.sh [sqlserver|postgres]" >&2; exit 2 ;;
esac

problems=0
env_value() { sed -n "s/^$1=//p" "$root/.env" 2>/dev/null | tail -n 1 | tr -d '\r'; }

# Compose: every service of the profile running, and healthy where it has a health check.
while read -r service state health; do
  if [[ "$state" != running || ( -n "$health" && "$health" != healthy ) ]]; then
    echo "failed   service $service ($state${health:+, $health})"; problems=$((problems + 1))
  else
    echo "ok       service $service"
  fi
done < <(docker compose --project-directory "$root" --profile "$engine" ps --all --format '{{.Service}} {{.State}} {{.Health}}')

password="$(env_value "$password_key")"
if [[ -z "$password" ]]; then
  echo "missing  $password_key in .env"; problems=$((problems + 1))
elif dotnet build "$root/backend/src/Tools/IAM.Tools.LocalSeed" -nologo -v q >/dev/null; then
  DOTNET_ENVIRONMENT=Development IAM_DB_PROVIDER="$provider" env "$password_key=$password" \
    dotnet run --no-build --project "$root/backend/src/Tools/IAM.Tools.LocalSeed" -- setup --check || problems=$((problems + 1))
else
  echo "failed   building the setup tool"; problems=$((problems + 1))
fi

# The API, only if it is running (LOCAL_ENVIRONMENT.md, 3a).
if curl -fsS -o /dev/null --max-time 5 http://127.0.0.1:5100/health/live 2>/dev/null; then
  echo "ok       API http://127.0.0.1:5100/health/live"
else
  echo "skipped  API (not running on http://127.0.0.1:5100)"
fi

if ((problems == 0)); then echo "Healthy."; else echo "Not healthy: $problems problems."; exit 1; fi
