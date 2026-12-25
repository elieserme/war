using System.Data;
using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Infrastructure.Data;

[DapperAot]
internal static class PgSql
{
    internal static Command<object?[]> Sql(this NpgsqlConnection connection, string sql, NpgsqlTransaction? transaction = null) =>
        DapperAotExtensions.Command(connection, transaction, sql, CommandType.Text, 0, Positional.Instance);

    internal static NpgsqlParameter Typed(NpgsqlDbType type, object? value) =>
        new() { NpgsqlDbType = type, Value = value ?? DBNull.Value };

    internal static void Bind(in UnifiedCommand command, object?[] args)
    {
        var parameters = (NpgsqlParameterCollection)command.Parameters;
        foreach (var value in args)
        {
            if (value is NpgsqlParameter parameter) parameters.Add(parameter);
            else parameters.AddWithValue(value ?? DBNull.Value);
        }
    }

    // PostgreSQL binds $1, $2, ... in insertion order, including arrays and typed nulls.
    private sealed class Positional : CommandFactory<object?[]>
    {
        internal static readonly Positional Instance = new();

        public override void AddParameters(in UnifiedCommand command, object?[] args) => Bind(command, args);
    }
}
