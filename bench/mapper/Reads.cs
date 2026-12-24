using System.Text.Json;
using System.Text.Json.Serialization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;
using Npgsql;
#if MAPPER
using Dapper;
#endif

namespace MapperBench;

internal sealed record Product(Guid Id, string Sku, string Name, decimal Price, bool Active);
internal sealed record Entry(Guid Id, string Account, string? Category, decimal Amount, decimal Balance);
internal sealed record Movement(Guid Id, string Sku, string Product, string Warehouse, decimal Quantity, decimal Cost);

[JsonSerializable(typeof(List<Product>))]
[JsonSerializable(typeof(List<Entry>))]
[JsonSerializable(typeof(List<Movement>))]
internal partial class BenchJson : JsonSerializerContext;

#if MAPPER
[DapperAot]
#endif
internal static class Reads
{
    internal static void Map(WebApplication app)
    {
        app.MapGet("/__bench/{kind}", async (string kind, Guid? id, HttpContext ctx, DbSession db, CancellationToken ct) =>
        {
            var permission = kind switch
            {
                "finance" => "financial_transactions.read",
                "report" => "stock.read",
                _ => "products.read"
            };
            var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, permission, ct);
            if (kind == "alloc") return (IResult)Results.Text(GC.GetTotalAllocatedBytes(true).ToString());
            var bytes = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                var company = caller.CompanyId;
                return kind switch
                {
                    "product" or "page" => JsonSerializer.SerializeToUtf8Bytes(
                        await Products(conn, company, id, token), BenchJson.Default.ListProduct),
                    "finance" => JsonSerializer.SerializeToUtf8Bytes(
                        await Finance(conn, company, token), BenchJson.Default.ListEntry),
                    "report" => JsonSerializer.SerializeToUtf8Bytes(
                        await Report(conn, company, token), BenchJson.Default.ListMovement),
                    _ => throw new ArgumentException(nameof(kind))
                };
            }, ct);
            return Results.Bytes(bytes, "application/json");
        }).ExcludeFromDescription();
    }

    private const string ProductSql = """
        select id, sku, name, sale_price as price, active from product
        where tenant_id = public.core_tenant(@Company) and company_uuid = public.core_company(@Company)
          and deleted_at is null
        """;
    private const string ById = ProductSql + " and id = @Id";
    private const string Page = ProductSql + " order by sku, id limit 100 offset 200";
    private const string FinanceSql = """
        select f.id, a.name as account, c.name as category, f.amount, f.balance_after as balance
        from financial_transaction f
        join financial_account a on a.tenant_id=f.tenant_id and a.company_uuid=f.company_uuid and a.id=f.account_id
          and a.deleted_at is null
        left join financial_category c on c.tenant_id=f.tenant_id and c.company_uuid=f.company_uuid and c.id=f.category_id
          and c.deleted_at is null
        where f.tenant_id=public.core_tenant(@Company) and f.company_uuid=public.core_company(@Company)
          and f.deleted_at is null order by f.created_at desc, f.id limit 100
        """;
    private const string ReportSql = """
        select m.id, p.sku, p.name as product, w.name as warehouse, m.quantity, m.total_cost as cost
        from stock_movement m
        join product p on p.tenant_id=m.tenant_id and p.company_uuid=m.company_uuid and p.id=m.product_id
          and p.deleted_at is null
        join warehouse w on w.tenant_id=m.tenant_id and w.company_uuid=m.company_uuid and w.id=m.warehouse_id
          and w.deleted_at is null
        where m.tenant_id=public.core_tenant(@Company) and m.company_uuid=public.core_company(@Company)
          and m.deleted_at is null order by m.id limit 10000
        """;

#if MAPPER
    internal sealed record Scope(string Company, CancellationToken CancellationToken);
    internal sealed record Key(string Company, Guid Id, CancellationToken CancellationToken);

    private static async Task<List<Product>> Products(NpgsqlConnection conn, string company, Guid? id, CancellationToken ct) =>
        id.HasValue
            ? (await conn.QueryAsync<Product>(ById, new Key(company, id.Value, ct))).AsList()
            : (await conn.QueryAsync<Product>(Page, new Scope(company, ct))).AsList();

    private static async Task<List<Entry>> Finance(NpgsqlConnection conn, string company, CancellationToken ct) =>
        (await conn.QueryAsync<Entry>(FinanceSql, new Scope(company, ct))).AsList();

    private static async Task<List<Movement>> Report(NpgsqlConnection conn, string company, CancellationToken ct) =>
        (await conn.QueryAsync<Movement>(ReportSql, new Scope(company, ct))).AsList();
#else
    private static async Task<List<Product>> Products(NpgsqlConnection conn, string company, Guid? id, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(id.HasValue ? ById : Page, conn);
        cmd.Parameters.AddWithValue("Company", company);
        if (id.HasValue) cmd.Parameters.AddWithValue("Id", id.Value);
        var rows = new List<Product>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            rows.Add(new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetDecimal(3), r.GetBoolean(4)));
        return rows;
    }

    private static async Task<List<Entry>> Finance(NpgsqlConnection conn, string company, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(FinanceSql, conn);
        cmd.Parameters.AddWithValue("Company", company);
        var rows = new List<Entry>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            rows.Add(new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetDecimal(3), r.GetDecimal(4)));
        return rows;
    }

    private static async Task<List<Movement>> Report(NpgsqlConnection conn, string company, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(ReportSql, conn);
        cmd.Parameters.AddWithValue("Company", company);
        var rows = new List<Movement>();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            rows.Add(new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetDecimal(4), r.GetDecimal(5)));
        return rows;
    }
#endif
}
