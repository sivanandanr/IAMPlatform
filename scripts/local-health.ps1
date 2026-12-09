# P0-014, DL-127: is the LOCAL DEVELOPMENT environment healthy? Checks the compose services, every database login, pending migrations,
# each host's settings, access control and the seed's roles, and the API if it is running. Changes nothing.
# Usage: pwsh scripts/local-health.ps1 [-Engine sqlserver|postgres]  (default: sqlserver)
[CmdletBinding()]
param([ValidateSet('sqlserver', 'postgres')][string]$Engine = 'sqlserver')
$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$provider, $passwordKey = if ($Engine -eq 'sqlserver') { 'SqlServer', 'MSSQL_SA_PASSWORD' } else { 'PostgreSql', 'POSTGRES_PASSWORD' }
$problems = 0

function Get-EnvValue([string]$Key) {
    $file = Join-Path $root '.env'
    if (-not (Test-Path $file)) { return '' }
    $line = Get-Content $file | Where-Object { $_ -like "$Key=*" } | Select-Object -Last 1
    if ($line) { $line.Substring($Key.Length + 1).Trim() } else { '' }
}

# Compose: every service of the profile running, and healthy where it has a health check.
foreach ($row in docker compose --project-directory $root --profile $Engine ps --all --format '{{.Service}} {{.State}} {{.Health}}') {
    $service, $state, $health = ($row -split ' ', 3) + @('', '')
    if ($state -ne 'running' -or ($health -and $health -ne 'healthy')) {
        Write-Host "failed   service $service ($state $health)"; $problems++
    }
    else { Write-Host "ok       service $service" }
}

$password = Get-EnvValue $passwordKey
if (-not $password) {
    Write-Host "missing  $passwordKey in .env"; $problems++
}
else {
    $project = Join-Path $root 'backend/src/Tools/IAM.Tools.LocalSeed'
    dotnet build $project -nologo -v q | Out-Null
    if ($LASTEXITCODE -ne 0) { Write-Host 'failed   building the setup tool'; $problems++ }
    else {
        $env:DOTNET_ENVIRONMENT = 'Development'
        $env:IAM_DB_PROVIDER = $provider
        Set-Item -Path "env:$passwordKey" -Value $password
        try {
            dotnet run --no-build --project $project -- setup --check
            if ($LASTEXITCODE -ne 0) { $problems++ }
        }
        finally {
            Remove-Item -Path "env:$passwordKey", 'env:IAM_DB_PROVIDER', 'env:DOTNET_ENVIRONMENT' -ErrorAction SilentlyContinue
        }
    }
}

# The API, only if it is running (LOCAL_ENVIRONMENT.md, 3a).
try {
    Invoke-WebRequest -Uri 'http://127.0.0.1:5100/health/live' -TimeoutSec 5 -UseBasicParsing | Out-Null
    Write-Host 'ok       API http://127.0.0.1:5100/health/live'
}
catch { Write-Host 'skipped  API (not running on http://127.0.0.1:5100)' }

if ($problems -eq 0) { Write-Host 'Healthy.' } else { Write-Host "Not healthy: $problems problems."; exit 1 }
