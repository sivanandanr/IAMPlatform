#!/usr/bin/env bash
# P0-014, DL-127: one command from nothing to a ready, seeded LOCAL DEVELOPMENT database.
# Starts compose with the chosen engine, builds the setup tool and runs it: logins, migrations, each host's user secrets, the access
# bootstrap, the two-person role changes and the seed. Safe to run again. Never removes volumes or data.
# Usage: scripts/local-up.sh [sqlserver|postgres]      (default: sqlserver)
# Runbook: docs/runbooks/LOCAL_ENVIRONMENT.md, "One-command setup".
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
engine="${1:-sqlserver}"
case "$engine" in
  sqlserver) provider=SqlServer; password_key=MSSQL_SA_PASSWORD ;;
  postgres) provider=PostgreSql; password_key=POSTGRES_PASSWORD ;;
  *) echo "Usage: scripts/local-up.sh [sqlserver|postgres]" >&2; exit 2 ;;
esac

for tool in dotnet docker; do
  command -v "$tool" >/dev/null 2>&1 || { echo "$tool is not installed (see LOCAL_ENVIRONMENT.md, Prerequisites)." >&2; exit 1; }
done

[[ -e "$root/.env" ]] || "$root/scripts/dev-env-init.sh"

# One value from .env, never printed. Values written by dev-env-init have no quotes or spaces.
env_value() { sed -n "s/^$1=//p" "$root/.env" | tail -n 1 | tr -d '\r'; }

if [[ "$engine" == sqlserver && "$(env_value MSSQL_ACCEPT_EULA)" != "Y" ]]; then
  echo "SQL Server needs MSSQL_ACCEPT_EULA=Y in .env, set by you if you accept the SQL Server Developer licence. Or use: scripts/local-up.sh postgres" >&2
  exit 1
fi

echo "Starting compose with the $engine profile..."
docker compose --project-directory "$root" --profile "$engine" up -d --wait

echo "Building the setup tool..."
dotnet build "$root/backend/src/Tools/IAM.Tools.LocalSeed" -nologo -v q

password="$(env_value "$password_key")"
[[ -n "$password" ]] || { echo "$password_key is missing from .env; run scripts/dev-env-init.sh --force on a fresh volume." >&2; exit 1; }

out="$root/.local/seed"
mkdir -p "$out"
DOTNET_ENVIRONMENT=Development IAM_DB_PROVIDER="$provider" env "$password_key=$password" \
  dotnet run --no-build --project "$root/backend/src/Tools/IAM.Tools.LocalSeed" -- setup --out "$out"
