using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class TerminalCatalogTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    [Fact]
    public async Task CatalogUsesOnlyMatchingEffectiveStoreRulesAndProducts()
    {
        var o = await Api.SignUp("Fiscal");
        var other = await Api.SignUp("Outra");
        var seller = await Api.Member(o, "seller");
        var store = (await Api.Get("/v1/stores", o)).Expect(200).S("0.id");
        var branch = await Api.Create(o, "/v1/stores", new { code = "F2", name = "Filial" });
        const string root = "/v1/fiscal/establishments/";
        const string catalog = "/homologation/nfce/catalog";
        var path = root + store;
        var rules = path + "/tax/rules";
        var url = path + catalog;
        var issuer = new { cnpj = o.CompanyId, state = "SP", municipality = "3550308", regime = "mei",
            revision = 0, stateRegistration = "123" };
        (await Api.Put(path, issuer, o)).Expect(200);
        (await Api.Put(root + branch, issuer, o)).Expect(200);
        var unitId = (await Api.Get("/v1/units?code=UN", o)).Expect(200).S("0.id");
        var body = new { sku = "CAF", name = "Café", unitId, salePrice = "12.50", ncm = "19059090", origin = 0 };
        var product = await Api.Create(o, "/v1/products", body);
        var mismatch = await Api.Create(o, "/v1/products", body with { sku = "CAF2", origin = 1 });
        var otherUnit = (await Api.Get("/v1/units?code=UN", other)).Expect(200).S("0.id");
        var foreign = await Api.Create(other, "/v1/products", body with { unitId = otherUnit });
        var ids = new[] { product, mismatch, product, foreign };
        var day = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-3));
        var scenario = new { regime = "mei", state = "SP", destination = "SP", operation = "sale", recipient = "consumer",
            classification = body.ncm, origin = 0, cest = (string?)null, municipality = (string?)null };
        var taxes = new[] { ("icms","102"), ("pis","07"), ("cofins","07") }.Select(x =>
            new { tax = x.Item1, code = x.Item2, rate = 0, reduction = 0, includeFreight = true, taxClass = (string?)null }).ToArray();
        var policy = new { scenario, validFrom = day.AddDays(-10), validUntil = (DateOnly?)null,
            reference = "Teste", cfop = "5102", components = taxes };
        (await Api.Post(url, Array.Empty<Guid>(), o)).Problem(422, "invalid_products");
        (await Api.Post(url, Enumerable.Repeat(product, 251).ToArray(), o)).Problem(422, "invalid_products");
        (await Api.Post(url, ids, seller)).Expect(403);
        (await Api.Post(url, ids, other)).Expect(404);
        (await Api.Post(rules, policy, seller)).Expect(403);
        (await Api.Post(rules, policy with { cfop = "6102" }, o)).Problem(422, "invalid_tax_rule");
        Assert.Empty((await Api.Post(url, ids, o)).Expect(200)["items"]!.AsObject());
        var create = rules + "?expectedVersion=0";
        var writes = await Task.WhenAll(Api.Post(create, policy, o), Api.Post(create, policy, o));
        var id = Assert.Single(writes, x => x.Status == 201).Expect(201).S("id");
        Assert.Single(writes, x => x.Status == 409).Problem(409, "stale_tax_rule");
        (await Api.Post(rules + "?expectedVersion=1", policy, o)).Problem(409, "tax_period_conflict");
        var result = (await Api.Post(url, ids, o)).Expect(200);
        Assert.Equal(day.ToString("yyyy-MM-dd"), result.S("date"));
        Assert.Equal("1", result.S("revision"));
        Assert.Equal("1", result.S("ruleRevision"));
        Assert.Single(result["items"]!.AsObject());
        Assert.Equal("CAF", result.S($"items.{product}.sku"));
        Assert.Equal("102", result.S($"items.{product}.csosn"));
        Assert.Equal("07", result.S($"items.{product}.cofins"));
        Assert.Equal("0", result.S($"items.{product}.price"));
        Assert.Empty((await Api.Post(root + branch + catalog, ids, o)).Expect(200)["items"]!.AsObject());
        var expired = policy with { validFrom = day.AddDays(-3), validUntil = day };
        (await Api.Post(rules + "?expectedVersion=1", expired, o)).Expect(201);
        (await Api.Post(rules, policy with { validFrom = day.AddDays(1) }, o)).Expect(201);
        Assert.Empty((await Api.Post(url, ids, o)).Expect(200)["items"]!.AsObject());
        Assert.Equal("3", (await Api.Get(rules, o)).Expect(200).S("0.version"));
        var taxable = policy with { scenario = scenario with { origin = 1 },
            components = [taxes[0] with { rate = 1 }, taxes[1], taxes[2]] };
        (await Api.Post(rules, taxable, o)).Expect(201);
        Assert.Empty((await Api.Post(url, ids, o)).Expect(200)["items"]!.AsObject());
        Assert.Equal(1L, await Api.Scalar<long>("""
            select count(*) from audit_logs where tenant_id = public.core_tenant($1)
              and company_uuid = public.core_company($1) and entity_id = $2 and entity_name = 'FiscalTaxRule'
            """, o.CompanyId, id));
        Assert.Equal(1L, await Api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = public.core_tenant($1)
              and company_uuid = public.core_company($1) and entity_id = $2 and entity_type = 'FiscalTaxRule'
            """, o.CompanyId, Guid.Parse(id)));
        (await Api.Put(path, issuer with { revision = 1, state = "RJ", municipality = "3304557" }, o)).Expect(200);
        (await Api.Post(url, ids, o)).Problem(422, "invalid_offline_issuer");
    }
}
