using System.Data;
using System.Data.Common;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace Decisao.Core.Api.Infrastructure.Data;

// One implicit transaction keeps SET LOCAL and the protected reads on the same connection.
[DapperAot]
internal sealed partial class PgReadBatch(NpgsqlConnection connection, NpgsqlTransaction? transaction = null)
{
    private readonly record struct Statement(string Sql, int Arity);
    private sealed record Template(Statement[] Statements, string Sql, string[] Names);

    // Direct mapping bounds retention even for many different filter combinations.
    // Only immutable SQL templates are shared. Values and parameters belong to this batch.
    private static readonly Template?[] Templates = new Template[128];
    private readonly List<Statement> _statements = [];
    private readonly List<object?> _values = [];
    internal int Count => _statements.Count;

    internal void Add(SqlQueryBuilder query) => Add(query.Sql, query.Parameters);

    internal void Add(string sql, IReadOnlyList<object?> values)
    {
        _statements.Add(new Statement(sql, values.Count));
        for (var i = 0; i < values.Count; i++) _values.Add(values[i]);
    }

    private Template GetTemplate()
    {
        var hash = new HashCode();
        var length = 0;
        foreach (var statement in _statements)
        {
            hash.Add(statement);
            length += statement.Sql.Length;
        }

        if (length > 8192 || _values.Count > 128) return Compile();
        ref var slot = ref Templates[(uint)hash.ToHashCode() % Templates.Length];
        var cached = Volatile.Read(ref slot);
        if (cached is not null && cached.Statements.AsSpan().SequenceEqual(
                CollectionsMarshal.AsSpan(_statements)))
            return cached;

        var template = Compile();
        Volatile.Write(ref slot, template);
        return template;
    }

    private Template Compile()
    {
        var text = new StringBuilder();
        var names = new string[_values.Count];
        var offset = 0;
        for (var index = 0; index < Count; index++)
        {
            if (index != 0) text.AppendLine(";");
            var (sql, arity) = _statements[index];
            // Each SELECT numbers from $1. Multi-result commands need unique named parameters.
            var start = 0;
            if (arity > 0)
            {
                var prefix = $"b{index}_";
                foreach (var token in Tokens().EnumerateMatches(sql))
                {
                    if (sql[token.Index] != '$') continue;
                    text.Append(sql, start, token.Index - start).Append('@').Append(prefix);
                    start = token.Index + 1;
                }
                for (var i = 1; i <= arity; i++) names[offset++] = prefix + i;
            }
            text.Append(sql, start, sql.Length - start);
        }
        return new Template(_statements.ToArray(), text.ToString(), names);
    }

    // Internal SELECT templates use positional parameters, quoted identifiers and standard string literals.
    [GeneratedRegex("""'(?:''|[^'])*'|"(?:""|[^"])*"|[$][1-9][0-9]*""")]
    private static partial Regex Tokens();

    private readonly record struct Arguments(string[] Names, List<object?> Values);

    private Command<Arguments> Build(out Arguments args)
    {
        var template = GetTemplate();
        args = new Arguments(template.Names, _values);
        return DapperAotExtensions.Command(connection, transaction, template.Sql, CommandType.Text, 0, Factory.Instance);
    }

    internal Task<DbDataReader> ExecuteReaderAsync(CancellationToken ct) =>
        Build(out var args).ExecuteReaderAsync(args, cancellationToken: ct);

    internal Task<long> CountAsync(CancellationToken ct) => Build(out var args).ExecuteScalarAsync<long>(args, ct);

    private sealed class Factory : CommandFactory<Arguments>
    {
        internal static readonly Factory Instance = new();

        public override void AddParameters(in UnifiedCommand command, Arguments args)
        {
            var parameters = (NpgsqlParameterCollection)command.Parameters;
            for (var i = 0; i < args.Names.Length; i++)
                parameters.AddWithValue(args.Names[i], args.Values[i] ?? DBNull.Value);
        }
    }
}
