using System.Diagnostics;
using System.Text.Json;
using Npgsql;

internal static class QueryProbe
{
    private const string Company = "11222333000181";

    public static async Task Run(NpgsqlConnectionStringBuilder options, NpgsqlConnection admin)
    {
        var sql = await Console.In.ReadToEndAsync();
        options.MaxPoolSize = 20;
        await using var pool = NpgsqlDataSource.Create(options.ConnectionString);
        await using var lookup = new NpgsqlCommand("""
            select m.id, t.family_id
            from membership m
            join public.custom_user u on u.id = m.user_id
            join public.refresh_token t on t.tenant_id=m.tenant_id and t.company_uuid=m.company_uuid and t.user_id=m.user_id
            where m.tenant_id=public.core_tenant($1) and m.company_uuid=public.core_company($1)
              and u.email='multi@example.test' and m.deleted_at is null and t.revoked_at is null
            """, admin);
        lookup.Parameters.AddWithValue(Company);
        Guid member, family;
        await using (var reader = await lookup.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync()) throw new InvalidOperationException();
            member = reader.GetGuid(0);
            family = reader.GetGuid(1);
            if (await reader.ReadAsync()) throw new InvalidOperationException();
        }

        async Task<double[]> Read(bool access)
        {
            var start = Stopwatch.GetTimestamp();
            await using var conn = await pool.OpenConnectionAsync();
            var opened = Stopwatch.GetTimestamp();
            await using var cmd = new NpgsqlCommand(access ? sql : "select 1", conn);
            if (access)
            {
                cmd.Parameters.AddWithValue(member);
                cmd.Parameters.AddWithValue(Company);
                cmd.Parameters.AddWithValue(family);
                cmd.Parameters.AddWithValue(7);
            }
            var sent = Stopwatch.GetTimestamp();
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) throw new InvalidOperationException();
            var received = Stopwatch.GetTimestamp();
            if (access ? !reader.GetBoolean(0) || !reader.GetBoolean(4) ||
                         reader.GetFieldValue<string[]>(7).Length != 3 ||
                         !reader.GetFieldValue<string[]>(8).Contains("colors.read")
                       : reader.GetInt32(0) != 1)
                throw new InvalidOperationException();
            return [Stopwatch.GetElapsedTime(start, opened).TotalMicroseconds,
                    Stopwatch.GetElapsedTime(sent, received).TotalMicroseconds];
        }

        async Task<double[][]> Block(bool access, int clients, int count)
        {
            var times = new double[count][];
            await Task.WhenAll(Enumerable.Range(0, clients).Select(async i =>
            {
                for (var j = i; j < count; j += clients) times[j] = await Read(access);
            }));
            return times;
        }

        foreach (var access in new[] { false, true })
            await Block(access, 32, 640);
        int[] levels = [1, 8, 32];
        for (var round = 0; round < 6; round++)
        for (var step = 0; step < 3; step++)
        foreach (var access in new[] { round % 2 == 0, round % 2 != 0 })
        {
            var clients = levels[(round + step) % levels.Length];
            await Block(access, clients, 96);
            await using var reset = new NpgsqlCommand("select pg_stat_statements_reset()", admin);
            await reset.ExecuteNonQueryAsync();
            var times = await Block(access, clients, 384);
            await using var stats = new NpgsqlCommand("""
                select calls, plans, total_plan_time, total_exec_time, rows
                from pg_stat_statements where userid='core_app'::regrole
                  and (query in ('select 1','select $1') or query like 'select m.status%join membership m%')
                """, admin);
            await using var result = await stats.ExecuteReaderAsync();
            if (!await result.ReadAsync() || result.GetInt64(0) != times.Length || result.GetInt64(4) != times.Length)
                throw new InvalidOperationException();
            var plans = result.GetInt64(1);
            var planning = result.GetDouble(2);
            var execution = result.GetDouble(3);
            if (await result.ReadAsync()) throw new InvalidOperationException();
            Console.WriteLine(JsonSerializer.Serialize(new { round, clients, access, plans, planning, execution, times }));
        }
    }
}
