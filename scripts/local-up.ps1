# P0-014, DL-127: one command from nothing to a ready, seeded LOCAL DEVELOPMENT database.
# Starts compose with the chosen engine, builds the setup tool and runs it: logins, migrations, each host's user secrets, the access
# bootstrap, the two-person role changes and the seed. Safe to run again. Never removes volumes or data.
# Usage: pwsh scripts/local-up.ps1 [-Engine sqlserver|postgres]      (default: sqlserver)
# Runbook: docs/runbooks/LOCAL_ENVIRONMENT.md, "One-command setup".
[CmdletBinding()]
param([ValidateSet('sqlserver', 'postgres')][string]$Engine = 'sqlserver')
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$provider, $passwordKey = if ($Engine -eq 'sqlserver') { 'SqlServer', 'MSSQL_SA_PASSWORD' } else { 'PostgreSql', 'POSTGRES_PASSWORD' }

foreach ($tool in 'dotnet', 'docker') {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { throw "$tool is not installed (see LOCAL_ENVIRONMENT.md, Prerequisites)." }
}

if (-not (Test-Path (Join-Path $root '.env'))) { & (Join-Path $PSScriptRoot 'dev-env-init.ps1') }

# One value from .env, never printed. Values written by dev-env-init have no quotes or spaces.
function Get-EnvValue([string]$Key) {
    $line = Get-Content (Join-Path $root '.env') | Where-Object { $_ -like "$Key=*" } | Select-Object -Last 1
    if ($line) { $line.Substring($Key.Length + 1).Trim() } else { '' }
}

if ($Engine -eq 'sqlserver' -and (Get-EnvValue 'MSSQL_ACCEPT_EULA') -ne 'Y') {
    throw 'SQL Server needs MSSQL_ACCEPT_EULA=Y in .env, set by you if you accept the SQL Server Developer licence. Or use: -Engine postgres'
}

Write-Host "Starting compose with the $Engine profile..."
docker compose --project-directory $root --profile $Engine up -d --wait
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host 'Building the setup tool...'
$project = Join-Path $root 'backend/src/Tools/IAM.Tools.LocalSeed'
dotnet build $project -nologo -v q
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$password = Get-EnvValue $passwordKey
if (-not $password) { throw "$passwordKey is missing from .env; run scripts/dev-env-init.ps1 -Force on a fresh volume." }

$out = Join-Path $root '.local/seed'
New-Item -ItemType Directory -Force -Path $out | Out-Null
# Set for the tool only, and removed again however it ends.
$env:DOTNET_ENVIRONMENT = 'Development'
$env:IAM_DB_PROVIDER = $provider
Set-Item -Path "env:$passwordKey" -Value $password
try {
    dotnet run --no-build --project $project -- setup --out $out
    exit $LASTEXITCODE
}
finally {
    Remove-Item -Path "env:$passwordKey", 'env:IAM_DB_PROVIDER', 'env:DOTNET_ENVIRONMENT' -ErrorAction SilentlyContinue
}
