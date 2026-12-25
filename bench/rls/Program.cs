using System.Diagnostics;
using System.Text.Json;
using Npgsql;

var options = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("CORE_MIGRATIONS_CONNECTION"));
Check(options.Host == "127.0.0.1" && options.Database == "saturation" && options.Username == "postgres");
await using var admin = new NpgsqlConnection(options.ConnectionString);
await admin.OpenAsync();
Check(await Scalar(admin, "select count(*) from pg_policy where polrelid='color'::regclass and polname in ('scope','color_scope')") == 1);
options.Username = "core_app";
options.Password = new Uri(Environment.GetEnvironmentVariable("DATABASE_URL")!).UserInfo.Split(':')[1];
options.MaxPoolSize = 1;
options.NoResetOnClose = true;
options.AutoPrepareMinUsages = 2;
options.MaxAutoPrepare = 256;
if (args is ["membership"])
{
    await QueryProbe.Run(options, admin);
    return;
}
await using var pool = NpgsqlDataSource.Create(options.ConnectionString);
var a = await Company("11222333000181");
var b = await Company("11444777000161");
var sibling = await Company("00000000000000");
Check(a.Tenant == sibling.Tenant && a.Company != sibling.Company && a.Tenant != b.Tenant);
const string probe = "select count(*) from active_color where name = 'PROBE'";
const string bind = "select set_config('core.tenant_id',$1::uuid::text,true), set_config('core.company_uuid',$2::uuid::text,true)";
int pid;
await using (var conn = await pool.OpenConnectionAsync())
{
    pid = conn.ProcessID;
    Check(await Scalar(conn, "select row_security_active('color')::int::bigint") == 1);
    Check(await Scalar(conn, probe) == 0);
    Check(await Scalar(conn, "select count(*) from color") == 0);
    try
    {
        await Execute(conn, "insert into color(company_uuid,id,name) values ($1,uuidv7(),'INVALID')", a.Company);
        throw new Exception("Unbound insert succeeded");
    }
    catch (PostgresException e) when (e.SqlState == "42501") { }
    await using var tx = await conn.BeginTransactionAsync();
    await Execute(conn, "select set_config('core.tenant_id',$1::uuid::text,true)", a.Tenant);
    Check(await Scalar(conn, probe) == 0);
    await tx.RollbackAsync();
}
foreach (var scope in new[] { a, b, sibling, a })
{
    await using var conn = await pool.OpenConnectionAsync();
    Check(conn.ProcessID == pid && await Scalar(conn, probe) == 0);
    await using var tx = await conn.BeginTransactionAsync();
    await Execute(conn, bind, scope.Tenant, scope.Company);
    Check(await Scalar(conn, probe) == 1);
    Check(await Scalar(conn, probe + " and company_uuid=$1", scope.Company) == 1);
    Check(await Execute(conn, "update color set name=name where company_uuid<>$1", scope.Company) == 0);
    Check(await Execute(conn, "delete from color where company_uuid<>$1", scope.Company) == 0);
    if (scope == a) await tx.CommitAsync(); else await tx.RollbackAsync();
    Check(await Scalar(conn, probe) == 0);
}
await using (var conn = await pool.OpenConnectionAsync())
{
    await using var tx = await conn.BeginTransactionAsync();
    await Execute(conn, bind, a.Tenant, b.Company);
    Check(await Scalar(conn, probe) == 0);
    await tx.RollbackAsync();
}
await using (var conn = await pool.OpenConnectionAsync())
{
    Check(conn.ProcessID == pid);
    await using var batch = new NpgsqlBatch(conn);
    var context = new NpgsqlBatchCommand(bind);
    context.Parameters.AddWithValue(a.Tenant);
    context.Parameters.AddWithValue(a.Company);
    batch.BatchCommands.Add(context);
    batch.BatchCommands.Add(new NpgsqlBatchCommand("select 1/0"));
    try
    {
        await batch.ExecuteNonQueryAsync();
        throw new Exception("Expected the batch to roll back");
    }
    catch (PostgresException e) when (e.SqlState == "22012") { }
    Check(await Scalar(conn, probe) == 0);
}
await using (var conn = await pool.OpenConnectionAsync())
{
    Check(conn.ProcessID == pid);
    await using var batch = new NpgsqlBatch(conn);
    var context = new NpgsqlBatchCommand(bind);
    context.Parameters.AddWithValue(a.Tenant);
    context.Parameters.AddWithValue(a.Company);
    batch.BatchCommands.Add(context);
    batch.BatchCommands.Add(new NpgsqlBatchCommand("select pg_sleep(5)"));
    using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
    try
    {
        await batch.ExecuteNonQueryAsync(cancel.Token);
        throw new Exception("Expected a canceled batch");
    }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    Check(await Scalar(conn, probe) == 0 && conn.ProcessID == pid);
}
Check(await Scalar(admin, probe) == 3);
Console.WriteLine("""{"isolation":"passed","companies":3,"tenants":2,"poolSize":1,"unboundInsert":"42501"}""");

await Execute(admin, """
    insert into color(company_uuid,id,name)
    select c.company_uuid, uuidv7(), 'ROW-' || i
    from company c cross join generate_series(1,2000) i
    where c.id in ('11222333000181','11444777000161','00000000000000')
    """);
await Execute(admin, "analyze color");
const string read = "select count(*) from active_color where tenant_id=$1 and company_uuid=$2 and name='PROBE'";
string[] modes = ["plain", "context", "policy", "batch", "implicit"];
for (var round = 0; round <= 15; round++)
{
    for (var i = 0; i < modes.Length; i++)
    {
        var mode = modes[(round + i) % modes.Length];
        await Execute(admin, mode is "plain" or "context"
            ? "alter table color disable row level security" : "alter table color enable row level security");
        var samples = new List<double>();
        for (var j = 0; j < 110; j++)
        {
            var start = Stopwatch.GetTimestamp();
            await Read(mode, j % 2 == 0 ? a : b);
            if (j >= 10) samples.Add(Math.Round(Stopwatch.GetElapsedTime(start).TotalMilliseconds, 4));
        }
        if (mode is "policy" or "batch" or "implicit")
        {
            await using var check = await pool.OpenConnectionAsync();
            Check(check.ProcessID == pid && await Scalar(check, probe) == 0);
        }
        if (round > 0) Console.WriteLine(JsonSerializer.Serialize(new { round, mode, samples }));
    }
}

async Task Read(string mode, (Guid Tenant, Guid Company) scope)
{
    await using var conn = await pool.OpenConnectionAsync();
    Check(conn.ProcessID == pid);
    if (mode == "plain")
    {
        Check(await Scalar(conn, read, scope.Tenant, scope.Company) == 1);
        return;
    }
    await using var tx = mode == "implicit" ? null : await conn.BeginTransactionAsync();
    if (mode is "batch" or "implicit")
    {
        await using var batch = new NpgsqlBatch(conn, tx);
        foreach (var query in new[] { bind, read })
        {
            var command = new NpgsqlBatchCommand(query);
            command.Parameters.AddWithValue(scope.Tenant);
            command.Parameters.AddWithValue(scope.Company);
            batch.BatchCommands.Add(command);
        }
        await using var reader = await batch.ExecuteReaderAsync();
        Check(await reader.NextResultAsync() && await reader.ReadAsync() && reader.GetInt64(0) == 1);
    }
    else
    {
        await Execute(conn, bind, scope.Tenant, scope.Company);
        Check(await Scalar(conn, read, scope.Tenant, scope.Company) == 1);
    }
    if (tx is not null) await tx.CommitAsync();
}

async Task<(Guid Tenant, Guid Company)> Company(string id)
{
    await using var cmd = new NpgsqlCommand("select tenant_id, company_uuid from company where id=$1", admin);
    cmd.Parameters.AddWithValue(id);
    await using var reader = await cmd.ExecuteReaderAsync();
    Check(await reader.ReadAsync());
    return (reader.GetGuid(0), reader.GetGuid(1));
}

static async Task<long> Scalar(NpgsqlConnection conn, string query, params Guid[] ids)
{
    await using var cmd = new NpgsqlCommand(query, conn);
    foreach (var id in ids) cmd.Parameters.AddWithValue(id);
    return (long)(await cmd.ExecuteScalarAsync())!;
}

static async Task<int> Execute(NpgsqlConnection conn, string query, params Guid[] ids)
{
    await using var cmd = new NpgsqlCommand(query, conn);
    foreach (var id in ids) cmd.Parameters.AddWithValue(id);
    return await cmd.ExecuteNonQueryAsync();
}

static void Check(bool valid, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
{
    if (!valid) throw new Exception($"Isolation check failed on line {line}");
}
