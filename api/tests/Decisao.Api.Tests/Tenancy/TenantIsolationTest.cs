using System.Text;
using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Tenancy;

// One database for every company: each company table has tenant_id, which the query
// filters of AppDb and the raw SQL (reports, locks, document numbers) compare with the
// company of the token, so a company never reads or writes the rows of another one
public sealed class TenantIsolationTest(ApiFactory factory) : ApiTest(factory)
{
    private static string Today() =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo")).DateTime)
            .ToString("yyyy-MM-dd");

    [Fact]
    public async Task NoTableIsUnderRowLevelSecurity()
    {
        var tables = await Api.Database.Query("""
            select c.relname from pg_class c join pg_namespace n on n.oid = c.relnamespace
            where n.nspname = 'public' and c.relkind = 'r' and (c.relrowsecurity or exists (select 1 from pg_policy p where p.polrelid = c.oid))
            """);
        Assert.Empty(tables);
    }

    // Ids are global, so a key on id alone would take the row of another company (TenantKeys)
    [Fact]
    public async Task EveryForeignKeyBetweenCompanyTablesHasTheTenant()
    {
        var tenant = "(select 1 from pg_attribute t where t.attrelid = {0} and t.attname = 'tenant_id' and t.attnotnull)";
        var keys = await Api.Database.Query($"""
            select c.conname, cardinality(c.conkey), (select attname from pg_attribute where attrelid = c.conrelid and attnum = c.conkey[1])
            from pg_constraint c
            where c.contype = 'f' and c.connamespace = 'public'::regnamespace
              and exists {string.Format(tenant, "c.conrelid")} and exists {string.Format(tenant, "c.confrelid")}
            """);
        Assert.True(keys.Count > 50, $"Only {keys.Count} keys between company tables");
        Assert.Empty(keys.Where(k => (int)k[1]! != 2 || (string)k[2]! != "tenant_id").Select(k => k[0]));
    }

    [Fact]
    public async Task TheDatabaseRefusesAReferenceToAnotherCompany()
    {
        var a = await Api.Signup("Loja A");
        var b = await Api.Signup("Loja B");
        var category = await Create(a, "/v1/product-categories", new { name = "Categoria de A" });
        var product = await Product(b, "B1");
        var body = (await Api.Get("/v1/products/" + product, b)).Expect(200).AsObject();
        body["categoryId"] = category;
        Invalid(await Api.Put("/v1/products/" + product, body, b), "categoryId");

        // Past the API too: the key (tenant_id, category_id) has no category of A in company B
        var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() =>
            Api.Database.Execute("update product set category_id = $1 where id = $2", Guid.Parse(category), Guid.Parse(product)));
        Assert.Equal("23503", error.SqlState);
        Assert.Equal(1, await Api.Database.Execute("update product set category_id = null where id = $1", Guid.Parse(product)));
    }

    [Fact]
    public async Task ACompanyNeverSeesTheRowsOfAnother()
    {
        var a = await Api.Signup("Loja A");
        var b = await Api.Signup("Loja B");
        var color = (await Api.Post("/v1/colors", new { name = "Azul exclusivo", rgb = "#0000ff" }, a)).Expect(201)["id"]!.GetValue<string>();
        (await Api.Get("/v1/colors/" + color, a)).Expect(200);
        (await Api.Get("/v1/colors/" + color, b)).Problem(404, "not_found");
        // A PUT is an upsert: for B the id is free, but the row of A keeps the key
        Assert.Equal(409, (await Api.Put("/v1/colors/" + color, new { name = "Roubado", rgb = "#000000" }, b)).Code);
        Assert.Equal("AZUL EXCLUSIVO", (await Api.Get("/v1/colors/" + color, a)).Expect(200)["name"]!.GetValue<string>());
        (await Api.Delete("/v1/colors/" + color, b)).Problem(404, "not_found");
        Assert.DoesNotContain(color, Strings((await Api.Get("/v1/colors", b)).Expect(200), "id"));
        Assert.Contains(color, Strings((await Api.Get("/v1/colors", a)).Expect(200), "id"));
        // The seed of each company is its own: the same codes, other ids
        var rolesA = Strings((await Api.Get("/v1/roles", a)).Expect(200), "id");
        var rolesB = Strings((await Api.Get("/v1/roles", b)).Expect(200), "id");
        Assert.Equal(7, rolesA.Count);
        Assert.Empty(rolesA.Intersect(rolesB));
    }

    [Fact]
    public async Task DocumentNumbersAndReportsAreOfTheCompany()
    {
        var a = await Api.Signup("Loja A");
        var b = await Api.Signup("Loja B");
        var product = await StockedProduct(a, "A", "50");
        var session = await OpenCash(a, "50");
        var sale = await Sale(a, new { productId = product, quantity = "2" });
        sale["complete"] = true;
        sale["payments"] = new[] { new { paymentMethodId = await Method(a, "pix"), amount = "100.00" } };
        var id = await Create(a, "/v1/sales-orders", sale);
        var count = await Create(a, "/v1/inventory-counts", new { warehouseId = await DefaultWarehouse(a), scope = "full" });
        (await Api.Post($"/v1/inventory-counts/{count}/start", null, a)).Expect(200);
        Assert.Equal("PV-000001", (await Api.Get("/v1/sales-orders/" + id, a)).Expect(200).S("code"));

        // Each company has its own sequence: the first sale of B is its number 1 too
        var other = await StockedProduct(b, "B", "10");
        var saleB = await Sale(b, new { productId = other, quantity = "1" });
        saleB["complete"] = true;
        saleB["payments"] = new[] { new { paymentMethodId = await Method(b, "pix"), amount = "10.00" } };
        var idB = await Create(b, "/v1/sales-orders", saleB);
        Assert.Equal("PV-000001", (await Api.Get("/v1/sales-orders/" + idB, b)).Expect(200).S("code"));

        // B runs every report over the period of A's sale: none of A's rows, and A's documents are not found
        var today = Today();
        var values = new Dictionary<string, string> { ["dateFrom"] = today, ["dateTo"] = today, ["kind"] = "receivable", ["month"] = today[..7] };
        foreach (var report in (await Api.Get("/v1/reports", b)).Expect(200).AsArray())
        {
            var name = report.S("id")!;
            if (name is "cash-session" or "inventory-count-sheet")
            {
                var param = name == "cash-session" ? "sessionId=" + session : "countId=" + count;
                (await Api.Get($"/v1/reports/{name}?{param}", b)).Problem(404, "not_found");
                continue;
            }
            var query = new StringBuilder($"/v1/reports/{name}?");
            foreach (var param in report!["params"]!.AsArray())
            {
                if (values.TryGetValue(param.S("name")!, out var value) && (param.S("required") == "True" || name == "dre"))
                {
                    query.Append(param.S("name")).Append('=').Append(value).Append('&');
                }
            }
            var rows = (await Api.Get(query.ToString(), b)).Expect(200)["rows"]!.AsArray();
            var codes = rows.Select(r => r.S("sku") ?? r.S("code") ?? r.S("label")).Where(v => v is not null).ToList();
            Assert.DoesNotContain("A", codes);
            Assert.DoesNotContain("A — Produto A", codes);
            if (name is "sales" or "sales-orders" or "abc-curve")
            {
                // Only B's own sale
                Assert.True(rows.Count == 1, $"{name}: {rows.ToJsonString()}");
            }
        }
    }
}
