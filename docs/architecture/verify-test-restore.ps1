#requires -Version 7.4
# Run only against a disposable PostgreSQL 18 container created for Decisao.Tests.
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^[a-f0-9]{64}$')]
    [string] $SourceContainer,
    [switch] $Probe
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$src = $SourceContainer
if ((docker inspect --format '{{.Config.Image}}' $src) -ne 'postgres:18') {
    throw 'Expected the disposable postgres:18 test image.'
}
$dbName = docker exec $src psql -X -U postgres -Atc "SELECT datname FROM pg_database WHERE datname ~ '^foundation_[a-f0-9]{32}$' ORDER BY pg_database_size(datname) DESC LIMIT 1"
if ($dbName -notmatch '^foundation_[a-f0-9]{32}$') { throw 'No running test database.' }

# Compare the row count and a deterministic checksum per table in the same snapshot as pg_dump.
# Intended for small synthetic fixtures only. Never emit row values or hashes.
$check = @'
SELECT 'companies',count(*)::text FROM organization.company;
SELECT 'sales',count(*)::text FROM sales.sale;
SELECT 'revisions',count(*)::text FROM audit.revision;
SELECT 'pairs',count(*)::text FROM finance.ledger_pair;
SELECT 'stock',count(*)::text FROM inventory.balance;
SELECT 'documents',count(*)::text FROM simulation.document;
SELECT 'files',count(*)::text FROM service.evidence;
SELECT 'tables',count(*)::text FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema');
SELECT 'rls',count(*)::text FROM pg_class WHERE relkind='r' AND relrowsecurity AND relforcerowsecurity;
SELECT format('SELECT %L, count(*), md5(coalesce(string_agg(md5(to_jsonb(t)::text), '''' ORDER BY md5(to_jsonb(t)::text)), '''')) FROM %I.%I t;', schemaname||'.'||tablename,schemaname,tablename)
FROM pg_tables WHERE schemaname NOT IN ('pg_catalog','information_schema') ORDER BY 1
\gexec
'@
$dump = @'
BEGIN ISOLATION LEVEL REPEATABLE READ READ ONLY;
SELECT pg_export_snapshot() as snapshot
\gset
\setenv SNAPSHOT :snapshot
\! pg_dump --snapshot="$SNAPSHOT" --no-owner --no-privileges -Fc -U postgres -d SOURCE -f /tmp/COPY_ID.dump
'@
$archive = [Guid]::NewGuid().ToString('N')
$dump = $dump.Replace('COPY_ID', $archive)
$timer = [Diagnostics.Stopwatch]::StartNew()
$before = ($dump.Replace("SOURCE", $dbName) + "`n" + $check + "`nCOMMIT;") | docker exec -i $src psql -XqAt -U postgres -v ON_ERROR_STOP=1 -d $dbName
if ($LASTEXITCODE -ne 0 -or $before.Count -lt 10) { throw 'Source check failed.' }

$savedPassword = $env:POSTGRES_PASSWORD
try {
    $env:POSTGRES_PASSWORD = [Guid]::NewGuid().ToString('N')
    $dst = docker run --rm --network none -d -e POSTGRES_PASSWORD postgres:18
} finally {
    $env:POSTGRES_PASSWORD = $savedPassword
}
if ($dst -notmatch '^[a-f0-9]{64}$') { throw 'Invalid target ID.' }
try {
    for ($i = 0; $i -lt 40; $i++) {
        $PSNativeCommandUseErrorActionPreference = $false
        docker exec $dst pg_isready -h 127.0.0.1 -U postgres -q
        $PSNativeCommandUseErrorActionPreference = $true
        if ($LASTEXITCODE -eq 0) { break }
        Start-Sleep -Seconds 1
    }
    if ($i -eq 40) { throw 'Restore server did not become ready.' }
    docker exec $src cat "/tmp/$archive.dump" | docker exec -i $dst pg_restore --exit-on-error --no-owner --no-privileges -U postgres -d postgres
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    $after = $check | docker exec -i $dst psql -XqAt -U postgres -v ON_ERROR_STOP=1 -d postgres
    if ($LASTEXITCODE -ne 0 -or $after.Count -ne $before.Count) { throw 'Target check failed.' }
    $after | Select-Object -First 9
    if (Compare-Object $before $after -CaseSensitive) { throw 'Data mismatch.' }
    "Verified $($after.Count - 9) tables in $($timer.Elapsed.TotalSeconds) seconds"
    if ($Probe) {
        # All setup below runs on the isolated restore. Do not grant the test role access to the scope map.
        @'
CREATE ROLE probe_reader NOLOGIN NOSUPERUSER NOBYPASSRLS;
GRANT USAGE ON SCHEMA sales,inventory TO probe_reader;
GRANT SELECT ON sales.sale,inventory.balance TO probe_reader;
CREATE TABLE public.probe_scope AS
    SELECT row_number() OVER (ORDER BY tenant_id, id) AS n, tenant_id, id AS company_id,
           (SELECT count(*) FROM sales.sale WHERE tenant_id=c.tenant_id AND company_id=c.id) AS sales_count,
           (SELECT count(*) FROM inventory.balance WHERE tenant_id=c.tenant_id AND company_id=c.id) AS balances_count
    FROM organization.company c;
DO $$ BEGIN
    IF (SELECT count(DISTINCT tenant_id) FROM public.probe_scope) < 2 THEN
        RAISE EXCEPTION 'The fixture needs at least two tenants.';
    END IF;
END $$;
'@ | docker exec -i $dst psql -XqAt -U postgres -v ON_ERROR_STOP=1 -d postgres
        $companies = [int](docker exec $dst psql -XAt -U postgres -d postgres -c 'SELECT count(*) FROM public.probe_scope')
        @'
\set n random(1, :companies)
BEGIN READ ONLY;
SELECT set_config('app.tenant_id', tenant_id::text, true) AS t,
       set_config('app.company_id', company_id::text, true) AS c,
       sales_count, balances_count FROM public.probe_scope WHERE n=:n
\gset
SET LOCAL ROLE probe_reader;
SELECT 1 / ((count(*) = :sales_count AND count(*) FILTER (WHERE tenant_id<>current_setting('app.tenant_id')::uuid OR company_id<>current_setting('app.company_id')::uuid) = 0)::int) FROM sales.sale;
SELECT 1 / ((count(*) = :balances_count AND count(*) FILTER (WHERE tenant_id<>current_setting('app.tenant_id')::uuid OR company_id<>current_setting('app.company_id')::uuid) = 0)::int) FROM inventory.balance;
COMMIT;
'@ | docker exec -i $dst tee /tmp/rls.sql | Out-Null
        docker exec $dst pgbench -U postgres -n -c 4 -j 2 -t 250 -D "companies=$companies" -l --log-prefix=/tmp/scope -f /tmp/rls.sql postgres
        $latencies = @(docker exec $dst sh -c 'cat /tmp/scope.*' |
            ForEach-Object { [int](($_ -split ' ')[2]) } | Sort-Object)
        if ($latencies.Count -ne 1000) { throw 'Incomplete load probe.' }
        "p95=$($latencies[949]) us p99=$($latencies[989]) us"
    }
} finally {
    docker stop $dst | Out-Null
}
