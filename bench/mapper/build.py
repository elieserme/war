"""Create two private API trees. No benchmark endpoint is added to the Core project."""
from pathlib import Path
import shutil
import sys

root = Path(sys.argv[1]).resolve()
for mode in ("direct", "mapper"):
    dest = root / mode
    shutil.copytree("core/src", dest / "src", ignore=shutil.ignore_patterns("bin", "obj", ".env*", "*.pfx", "*.pem"))
    for name in ["Directory.Build.props", "global.json"]:
        shutil.copy(Path("core") / name, dest)
    api = dest / "src/Decisao.Core.Api"
    shutil.copy("bench/mapper/Reads.cs", api)
    program = api / "Program.cs"
    src = program.read_text()
    assert src.count("await app.RunAsync();") == 1
    program.write_text(src.replace("await app.RunAsync();", "MapperBench.Reads.Map(app);\nawait app.RunAsync();"))
    if mode == "direct":
        continue
    project = api / "Decisao.Core.Api.csproj"
    project.write_text(project.read_text().replace("<PublishAot>", "<DefineConstants>$(DefineConstants);MAPPER</DefineConstants>\n    <PublishAot>"))
    sales = api / "Features/Sales"
    p = sales / "SalesEndpoints.cs"
    p.write_text(p.read_text().replace("private sealed record PaymentMethodMeta(", "internal sealed record PaymentMethodMeta("))
    p = sales / "SaleLookups.cs"
    src = "using Dapper;\n" + p.read_text()
    src = src.replace("    private static async Task<Dictionary<Guid, SaleProduct>>", """    internal sealed record Lookup(string Company, Guid[] Ids, CancellationToken CancellationToken);
    internal sealed record PriceRow(Guid Id, string Name, decimal Price, decimal? Promo, DateTime? Starts, DateTime? Ends, string Code);

    [DapperAot]
    private static async Task<Dictionary<Guid, SaleProduct>>""")
    start = src.index("        await using var cmd")
    end = src.index("        return products;", start)
    src = src[:start] + '''        var rows = await tx.Connection.QueryAsync<PriceRow>("""
            select p.id, p.name, p.sale_price as price, p.promo_price as promo, p.promo_starts_at as starts,
                   p.promo_ends_at as ends, u.code
            from active_product p
            join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where p.tenant_id = public.core_tenant(@Company) and p.company_uuid = public.core_company(@Company)
              and p.id = any(@Ids)
            """, new Lookup(tx.TenantId, ids, ct), tx.Transaction);
        var products = new Dictionary<Guid, SaleProduct>(ids.Length);
        foreach (var row in rows)
        {
            var promotion = row.Promo.HasValue && (!row.Starts.HasValue || row.Starts <= tx.Now.UtcDateTime)
                && (!row.Ends.HasValue || row.Ends > tx.Now.UtcDateTime);
            products.Add(row.Id, new(row.Name, row.Code, promotion ? row.Promo!.Value : row.Price));
        }
''' + src[end:]
    src = src.replace("    private static async Task<Dictionary<Guid, PaymentMethodMeta>>", "    [DapperAot]\n    private static async Task<Dictionary<Guid, PaymentMethodMeta>>")
    start = src.index("        await using var cmd")
    p.write_text(src[:start] + '''        var rows = await tx.Connection.QueryAsync<PaymentMethodMeta>("""
            select id, name, kind, financial_account_id as FinancialAccountId, fee_percent as FeePercent,
                   days_to_settle as DaysToSettle, max_installments as MaxInstallments,
                   generates_receivable as GeneratesReceivable, allows_change as AllowsChange, active
            from active_payment_method
            where tenant_id = public.core_tenant(@Company) and company_uuid = public.core_company(@Company)
              and id = any(@Ids)
            """, new Lookup(tx.TenantId, ids, ct), tx.Transaction);
        return rows.ToDictionary(row => row.Id);
    }
}
''')
