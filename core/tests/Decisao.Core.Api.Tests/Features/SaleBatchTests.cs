using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class SalesTests
{
    [Fact]
    public async Task InvalidProductDoesNotWaitForAnotherSaleNumber()
    {
        var owner = await Api.SignUp("Loja A");
        var body = await Sale(owner, new { productId = Guid.CreateVersion7(), quantity = "1" });
        var db = Api.Services.GetRequiredService<DbSession>();
        await using var tx = await db.BeginWriteAsync(owner.CompanyId, Guid.Parse(owner.UserId()));
        await tx.NextDocumentNumberAsync("sales_order", CancellationToken.None);

        var reply = await Api.Post("/v1/sales-orders", body, owner).WaitAsync(TimeSpan.FromSeconds(5));
        reply.Invalid("items[0].productId");
    }

    [Theory]
    [InlineData(10, "1.00", "0.40", "9.9000")]
    [InlineData(11, "1.10", "0.44", "9.8900")]
    [InlineData(129, "12.90", "5.16", "8.7100")]
    public async Task RepeatedProductsAcrossBatchesKeepOrderCostAndOfflineIdentity(
        int count, string total, string cost, string remaining)
    {
        var owner = await Api.SignUp("Loja A");
        var product = await Stocked(owner, "A", "10");
        var session = await OpenCash(owner, "0");
        var cash = await Method(owner, "cash");
        var items = Enumerable.Range(1, count).Select(line =>
            new { productId = product, quantity = "0.01", description = $"Item {line}" }).ToArray();
        var body = await Sale(owner, items);
        var id = Guid.CreateVersion7().ToString();
        body["id"] = id;
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = cash, amount = total });

        (await Api.Post("/v1/sales-orders", body, owner)).Expect(201);
        var retry = (await Api.Post("/v1/sales-orders", body, owner)).Expect(200);
        Assert.Equal(id, retry.S("id"));
        Assert.Equal("completed", retry.S("status"));
        Assert.Equal(total, retry.S("total"));
        Assert.Equal(cost, retry.S("totalCost"));
        Assert.Equal(items.Select(i => i.description), retry["items"].All("description"));
        Assert.Equal("4.0000", retry["items"]![count - 1].S("unitCost"));
        Assert.Equal(remaining, await Available(owner, product));
        Assert.True(await Api.Scalar<bool>("""
            select count(*) = $3 and count(distinct m.id) = $3
               and bool_and(l.user_id is not distinct from $4 and l.old_values is null
                            and l.new_values is not distinct from to_jsonb(m))
            from stock_movement m
            left join audit_logs l on l.tenant_id = m.tenant_id and l.company_uuid = m.company_uuid
                and l.entity_name = 'StockMovement' and l.entity_id = m.id::text and l.action = 'create'
            where m.tenant_id = public.core_tenant($1) and m.company_uuid = public.core_company($1)
              and m.reason = 'sale' and m.source_id = $2
            """, owner.CompanyId, Guid.Parse(id), count, Guid.Parse(owner.UserId())));
        var revisions = (await Api.Get($"/v1/sales-orders/{id}/revisions", owner)).Expect(200);
        Assert.Equal(["create"], revisions.All("type"));
        var snapshot = revisions[0]!["data"]!;
        Assert.Equal("completed", snapshot.S("status"));
        Assert.Equal(cost, snapshot.S("totalCost"));
        Assert.Equal(retry["items"].All("id"), snapshot["items"].All("id"));
        Assert.Equal("4.0000", snapshot["items"]![count - 1].S("unitCost"));
        var summary = (await Api.Get($"/v1/cash-sessions/{session}/summary", owner)).Expect(200);
        Assert.Equal(total, summary.S("cashSales"));
    }

    [Fact]
    public async Task RepeatedProductsRecordIntermediateBalancesAndRejectPartialSales()
    {
        var owner = await Api.SignUp("Loja A");
        var a = await Stocked(owner, "A", "10");
        var b = await Stocked(owner, "B", "10");
        var body = await Sale(owner, new { productId = a, quantity = "2" },
            new { productId = b, quantity = "1" }, new { productId = a, quantity = "3" });
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = await Method(owner, "pix"), amount = "60" });
        var sale = (await Api.Post("/v1/sales-orders", body, owner)).Expect(201);
        Assert.Equal("24.00", sale.S("totalCost"));
        Assert.Equal("5.0000", await Available(owner, a));
        Assert.Equal("9.0000", await Available(owner, b));

        body["items"]![2]!["quantity"] = "4";
        body["payments"]![0]!["amount"] = "70";
        (await Api.Post("/v1/sales-orders", body, owner)).Problem(409, "insufficient_stock");
        Assert.Equal("5.0000", await Available(owner, a));
        Assert.Equal("9.0000", await Available(owner, b));
        var moves = (await Api.Get($"/v1/products/{a}/movements", owner)).Expect(200);
        Assert.Equal(["5.0000", "8.0000", "10.0000"], moves.All("balanceAfter"));
        Assert.Equal(["12.00", "8.00", "40.00"], moves.All("totalCost"));
    }

    [Fact]
    public async Task ConflictingItemIdsRollBackQuickSaleAndAllowRetry()
    {
        var owner = await Api.SignUp("Loja A");
        var product = await Stocked(owner, "A", "10");
        var session = await OpenCash(owner, "0");
        var itemId = Guid.CreateVersion7().ToString();
        var item = new { id = itemId, productId = product, quantity = "1" };
        var body = await Sale(owner, item, item);
        body["id"] = Guid.CreateVersion7().ToString();
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = await Method(owner, "cash"), amount = "20" });

        (await Api.Post("/v1/sales-orders", body, owner)).Expect(409);
        Assert.Empty((await Api.Get("/v1/sales-orders", owner)).Expect(200).AsArray());
        Assert.Equal("10.0000", await Available(owner, product));
        var summary = (await Api.Get($"/v1/cash-sessions/{session}/summary", owner)).Expect(200);
        Assert.Equal("0.00", summary.S("cashSales"));

        var secondId = Guid.CreateVersion7().ToString();
        body["items"]![1]!["id"] = secondId;
        var created = (await Api.Post("/v1/sales-orders", body, owner)).Expect(201);
        Assert.Equal("1", created.S("number"));
        Assert.Equal([itemId, secondId], created["items"].All("id"));
        Assert.Equal("8.00", created.S("totalCost"));
        Assert.Equal("8.0000", await Available(owner, product));
    }

    [Fact]
    public async Task ForeignProductsAndMethodsPreserveErrorContractsWithoutMovingStock()
    {
        var owner = await Api.SignUp("Loja A");
        var other = await Api.SignUp("Loja B");
        var product = await Stocked(owner, "A", "10");
        var foreign = await Stocked(other, "B", "10");
        var body = await Sale(owner, new { productId = product, quantity = "1" },
            new { productId = foreign, quantity = "1" });
        (await Api.Post("/v1/sales-orders", body, owner)).Invalid("items[1].productId");

        body["items"]![1]!["productId"] = product;
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = await Method(owner, "pix"), amount = "10" },
            new { paymentMethodId = await Method(other, "pix"), amount = "10" });
        // The create path inserts the payments before completion and enforces the company FK.
        (await Api.Post("/v1/sales-orders", body, owner)).Expect(409);
        Assert.Empty((await Api.Get("/v1/sales-orders", owner)).Expect(200).AsArray());

        var draft = await Api.Create(owner, "/v1/sales-orders",
            await Sale(owner, new { productId = product, quantity = "2" }));
        (await Api.Post($"/v1/sales-orders/{draft}/complete", new { payments = body["payments"] }, owner))
            .Invalid("payments[1].paymentMethodId");
        Assert.Equal("draft", (await Api.Get($"/v1/sales-orders/{draft}", owner)).Expect(200).S("status"));
        Assert.Equal("10.0000", await Available(owner, product));
    }

    [Fact]
    public async Task DraftKeepsAllChildrenAcrossBatchBoundaries()
    {
        var owner = await Api.SignUp("Loja A");
        var product = await Stocked(owner, "A", "10");
        var body = await Sale(owner, Enumerable.Range(0, 130)
            .Select(i => (object)new { productId = product, quantity = 1, description = $"ITEM {i}" }).ToArray());
        var id = await Api.Create(owner, "/v1/sales-orders", body);
        var draft = (await Api.Get($"/v1/sales-orders/{id}", owner)).Expect(200);
        Assert.Equal(130, draft["items"]!.AsArray().Count);
        Assert.Equal("1300.00", draft.S("total"));
        Assert.Equal("10.0000", await Available(owner, product));
    }

    [Fact]
    public async Task RepeatedCardPaymentsRoundEachFeeAndReverseBothSettlements()
    {
        var owner = await Api.SignUp("Loja A");
        var product = await Stocked(owner, "A", "20.20");
        var card = await Method(owner, "credit_card");
        var method = (await Api.Get("/v1/payment-methods/" + card, owner)).Expect(200);
        method["feePercent"] = "3.5";
        (await Api.Put("/v1/payment-methods/" + card, method, owner)).Expect(204);

        var body = await Sale(owner, new { productId = product, quantity = "1" });
        body["complete"] = true;
        body["payments"] = Payments(new { paymentMethodId = card, amount = "10.10" },
            new { paymentMethodId = card, amount = "10.10" });
        var id = await Api.Create(owner, "/v1/sales-orders", body);
        var account = method.S("financialAccountId");
        var titles = (await Api.Get($"/v1/financial-titles?sourceType=sales_order&sourceId={id}", owner)).Expect(200);
        Assert.Equal(2, titles.AsArray().Count);
        Assert.All(titles.AsArray(), title =>
            Assert.Equal("0.35", Assert.Single(title!["installments"]!.AsArray()).S("feeAmount")));
        Assert.Equal("19.50", await Balance(owner, account));
        Assert.Equal("9.0000", await Available(owner, product));

        (await Api.Post($"/v1/sales-orders/{id}/cancel", new { reason = "Erro" }, owner)).Expect(200);
        Assert.Equal("0.00", await Balance(owner, account));
        Assert.Equal("10.0000", await Available(owner, product));
    }
}
