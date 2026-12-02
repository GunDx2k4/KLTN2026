[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$defaultDatabase = 'BadmintonClub'
$runId = [DateTime]::UtcNow.ToString('yyyyMMddHHmmss') + '_' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
$stagingDatabase = "badmintonclub_seed_$runId"
$backupDatabase = "badmintonclub_backup_$runId"
$previousConnection = [Environment]::GetEnvironmentVariable('ConnectionStrings__Database', 'Process')

function Invoke-LocalPostgres {
    param([string]$Database, [string]$Sql)

    $Sql | & docker exec -i postgres psql -U admin -d $Database -w -X -qAt -v ON_ERROR_STOP=1
    if ($LASTEXITCODE -ne 0) {
        throw "PostgreSQL command failed for '$Database'."
    }
}

Push-Location $projectRoot
try {
    $configPath = 'src/Hosts/LegendsTeamVN.BadmintonClub.Migrator/appsettings.Development.json'
    $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    $connection = [System.Data.Common.DbConnectionStringBuilder]::new()
    $connection.set_ConnectionString($config.ConnectionStrings.Database)
    if ($connection['Host'] -notin @('localhost', '127.0.0.1') -or
        [string]$connection['Port'] -ne '5432' -or $connection['Database'] -cne $defaultDatabase -or
        $connection['Username'] -ne 'admin') {
        throw 'Expected the local BadmintonClub database on PostgreSQL port 5432.'
    }

    $ports = & docker port postgres 5432/tcp
    if ($LASTEXITCODE -ne 0 -or !($ports -match '^(0\.0\.0\.0|127\.0\.0\.1):5432$')) {
        throw 'Start the local postgres container with port 5432 published.'
    }
    $existing = Invoke-LocalPostgres 'postgres' "SELECT datname FROM pg_database WHERE datname = '$defaultDatabase';"
    if ($existing -cne $defaultDatabase) {
        throw "Database '$defaultDatabase' does not exist in the local postgres container."
    }

    Invoke-LocalPostgres 'postgres' "CREATE DATABASE `"$stagingDatabase`";"
    $connection['Database'] = $stagingDatabase
    $env:ConnectionStrings__Database = $connection.get_ConnectionString()
    & dotnet run --project src/Hosts/LegendsTeamVN.BadmintonClub.Migrator -- --Seeding:Enabled=true --Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore=Warning
    if ($LASTEXITCODE -ne 0) {
        throw "Seed failed in '$stagingDatabase'. The original database is available."
    }

    $seeded = Invoke-LocalPostgres $stagingDatabase @'
SELECT EXISTS (SELECT 1 FROM club_group WHERE code = 'CLB-CAUGIAY')
   AND EXISTS (SELECT 1 FROM group_review WHERE id_session IS NOT NULL);
'@
    if ($seeded -ne 't') {
        throw "Seed verification failed in '$stagingDatabase'. The original database is available."
    }

    Invoke-LocalPostgres 'postgres' "ALTER DATABASE `"$defaultDatabase`" WITH ALLOW_CONNECTIONS false;"
    try {
        Invoke-LocalPostgres 'postgres' @"
SELECT pg_terminate_backend(pid, 5000)
  FROM pg_stat_activity WHERE datname IN ('$defaultDatabase', '$stagingDatabase');
BEGIN;
ALTER DATABASE "$defaultDatabase" RENAME TO "$backupDatabase";
ALTER DATABASE "$stagingDatabase" RENAME TO "$defaultDatabase";
ALTER DATABASE "$backupDatabase" WITH ALLOW_CONNECTIONS true;
COMMIT;
"@ | Out-Null
    }
    catch {
        Invoke-LocalPostgres 'postgres' "ALTER DATABASE `"$defaultDatabase`" WITH ALLOW_CONNECTIONS true;"
        throw
    }

    Write-Output "Seeded database: $defaultDatabase"
    Write-Output "Previous database: $backupDatabase"
}
finally {
    [Environment]::SetEnvironmentVariable('ConnectionStrings__Database', $previousConnection, 'Process')
    Pop-Location
}
