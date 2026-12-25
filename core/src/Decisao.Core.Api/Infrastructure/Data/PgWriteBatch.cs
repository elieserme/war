using System.Data;
using Dapper;

namespace Decisao.Core.Api.Infrastructure.Data;

[DapperAot]
internal sealed class PgWriteBatch(DbWriteTx tx)
{
    private readonly List<Statement> _statements = [];
    internal int Count => _statements.Count;

    private sealed record Statement(string Sql, object?[] Args);

    internal void Add(string sql, object?[] args)
    {
        tx.Track(sql);
        _statements.Add(new Statement(sql, args));
    }

    internal async Task<int> ExecuteAsync(CancellationToken ct)
    {
        if (Count == 0) return 0;
        var first = _statements[0];
        var command = DapperAotExtensions.Command(tx.Connection, tx.Transaction, first.Sql,
            CommandType.Text, 0, Factory.Instance);
        var affected = await command.ExecuteAsync(_statements, Count, ct);
        _statements.Clear();
        return affected;
    }

    private sealed class Factory : CommandFactory<Statement>
    {
        internal static readonly Factory Instance = new();

        public override void AddParameters(in UnifiedCommand command, Statement args)
        {
            command.CommandText = args.Sql;
            PgSql.Bind(command, args.Args);
        }
    }
}
