using System.Data;
using System.Data.Common;
using System.Text;
using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Persistence.Interceptors;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Decisao.Api.Features.Reports;

/// <summary>
/// The SQL of a report or of the dashboard, with the company as $1: every company table it
/// reads names "tenant_id = $1". The conditions are added only when their value is given
/// (with "?" for it).
/// </summary>
public sealed class ReportSql
{
    private readonly StringBuilder text = new();
    private readonly List<object> args;

    public ReportSql(string tenantId, string sql)
    {
        args = [tenantId];
        text.Append(sql);
    }

    public string Text => text.ToString();

    public IReadOnlyList<object> Args => args;

    public ReportSql Push(string sql)
    {
        text.Append(sql);
        return this;
    }

    /// <summary>The placeholder of an argument, pushed with it</summary>
    public ReportSql Value(object arg)
    {
        args.Add(arg);
        text.Append('$').Append(args.Count);
        return this;
    }

    public ReportSql And(string condition, object? value)
    {
        if (value is null)
        {
            return this;
        }
        args.Add(value);
        text.Append(" and ").Append(condition.Replace("?", "$" + args.Count));
        return this;
    }

    public ReportSql When(bool on, string condition)
    {
        if (on)
        {
            text.Append(" and ").Append(condition);
        }
        return this;
    }
}

/// <summary>
/// The reads of a report on the connection of the context, in one repeatable-read
/// transaction: dates, instants, numbers (integers or decimals), texts, uuids and booleans
/// by the types of the columns
/// </summary>
public sealed class SqlReader(AppDbContext db, bool check) : IAsyncDisposable
{
    private IDbContextTransaction? tx;

    public AppDbContext Db => db;

    public string TenantId => db.CurrentTenantId;

    public ReportSql Sql(string text) => new(db.CurrentTenantId, text);

    public async Task Begin(CancellationToken ct)
    {
        tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
    }

    public async Task<List<object?[]>> Rows(ReportSql sql, CancellationToken ct = default)
    {
        if (check)
        {
            TenantSqlGuard.Verify(sql.Text);
        }
        await db.Database.OpenConnectionAsync(ct);
        await using var command = (NpgsqlCommand)db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql.Text;
        command.Transaction = (NpgsqlTransaction?)tx?.GetDbTransaction();
        foreach (var arg in sql.Args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg });
        }
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await Read(reader, ct);
    }

    /// <summary>The rows of each statement, all sent in one round trip (the dashboard)</summary>
    public async Task<List<List<object?[]>>> Batch(IReadOnlyList<ReportSql> sqls, CancellationToken ct = default)
    {
        await db.Database.OpenConnectionAsync(ct);
        await using var batch = new NpgsqlBatch((NpgsqlConnection)db.Database.GetDbConnection(), (NpgsqlTransaction?)tx?.GetDbTransaction());
        foreach (var sql in sqls)
        {
            if (check)
            {
                TenantSqlGuard.Verify(sql.Text);
            }
            var command = new NpgsqlBatchCommand(sql.Text);
            foreach (var arg in sql.Args)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = arg });
            }
            batch.BatchCommands.Add(command);
        }
        var results = new List<List<object?[]>>();
        await using var reader = await batch.ExecuteReaderAsync(ct);
        do
        {
            results.Add(await Read(reader, ct));
        }
        while (await reader.NextResultAsync(ct));
        return results;
    }

    private static async Task<List<object?[]>> Read(DbDataReader reader, CancellationToken ct)
    {
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(ct))
        {
            var cells = new object?[reader.FieldCount];
            for (var i = 0; i < cells.Length; i++)
            {
                cells[i] = Cell(reader, i);
            }
            rows.Add(cells);
        }
        return rows;
    }

    public async Task<object?> Scalar(ReportSql sql, CancellationToken ct = default) =>
        (await Rows(sql, ct)) is [var first, ..] && first.Length > 0 ? first[0] : null;

    private static object? Cell(DbDataReader reader, int i)
    {
        if (reader.IsDBNull(i))
        {
            return null;
        }
        if (reader.GetDataTypeName(i) == "date")
        {
            return reader.GetFieldValue<DateOnly>(i);
        }
        return reader.GetValue(i) switch
        {
            short s => (long)s,
            int n => (long)n,
            long l => l,
            DateTime at => DateTime.SpecifyKind(at, DateTimeKind.Utc),
            decimal or Guid or bool or string => reader.GetValue(i),
            var other => Convert.ToString(other, System.Globalization.CultureInfo.InvariantCulture),
        };
    }

    public async ValueTask DisposeAsync()
    {
        if (tx is not null)
        {
            await tx.DisposeAsync();
        }
        await db.Database.CloseConnectionAsync();
    }
}
