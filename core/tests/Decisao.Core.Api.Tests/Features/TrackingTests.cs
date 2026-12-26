using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>
/// Tracking of the stock by lot and serial number (04 §6.3): the lots of each document, where
/// each lot is, and its path from the purchase to the customer
/// </summary>
[Collection("api")]
public sealed partial class TrackingTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task<string> Unit(Session o) => (await Api.Get("/v1/units?code=UN", o)).Expect(200)[0].S("id");

    private async Task<string> Product(Session o, string sku, string tracking) => await Api.Create(o, "/v1/products", new
    {
        sku, name = "Produto " + sku, unitId = await Unit(o), salePrice = "20", costPrice = "5", tracking,
    });

    private async Task<string> DefaultWarehouse(Session o) => (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");

    private async Task<string> Store(Session o) => (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id");

    private Task<Reply> Action(string path, Session o) => Api.Post(path, new RawJson("null"), o);

    private static JsonNode Node(object value) => JsonSerializer.SerializeToNode(value)!;

    private async Task<JsonNode> LotOf(Session o, string product, string code)
    {
        var lots = (await Api.Get($"/v1/stock/lots?productId={product}&code={code}", o)).Expect(200);
        Assert.Single(lots.AsArray());
        return lots[0]!;
    }

    [Fact]
    public async Task ALotGoesFromThePurchaseToTheCustomer()
    {
        var o = await Api.SignUp("Loja A");
        var from = await DefaultWarehouse(o);
        var store = await Store(o);
        var vitrine = await Api.Create(o, "/v1/warehouses", new { storeId = store, code = "D02", name = "Vitrine" });
        var p = await Product(o, "VAC", "lot");
        Assert.Equal("lot", (await Api.Get("/v1/products/" + p, o)).Expect(200).S("tracking"));
        var plain = await Product(o, "PLAIN", "none");
        var supplier = await Api.Create(o, "/v1/partners", new
        {
            personType = "company",
            document = Decisao.Core.Api.Infrastructure.Security.DocumentValidator.CnpjWithDigits(Random.Shared.NextInt64(100_000_000_000, 999_999_999_999).ToString()),
            name = "Fornecedor", isSupplier = true,
        });
        JsonObject Receipt(params object[] items) => new() { ["supplierId"] = supplier, ["warehouseId"] = from, ["items"] = Node(items) };
        // The lots add to the quantity of the item; a product without tracking takes none
        (await Api.Post("/v1/purchase-receipts", Receipt(new { productId = p, quantity = "10", unitCost = "5",
            lots = new[] { new { code = "L1", quantity = "6" } } }), o)).Invalid("items[0].lots");
        (await Api.Post("/v1/purchase-receipts", Receipt(new { productId = plain, quantity = "1", unitCost = "5",
            lots = new[] { new { code = "L1" } } }), o)).Invalid("items[0].lots");
        (await Api.Post("/v1/purchase-receipts", Receipt(new { productId = p, quantity = "1", unitCost = "5",
            lots = new[] { new { code = "L1", expirationDate = "2027-13-01" } } }), o)).Invalid("items[0].lots[0].expirationDate");
        // A draft may lack them, the confirmation needs them
        var missing = await Api.Create(o, "/v1/purchase-receipts", Receipt(new { productId = p, quantity = "2", unitCost = "5" }));
        (await Action($"/v1/purchase-receipts/{missing}/confirm", o)).Invalid("items[0].lots");
        var id = await Api.Create(o, "/v1/purchase-receipts", Receipt(new
        {
            productId = p, quantity = "10", unitCost = "5",
            lots = new object[]
            {
                new { code = " L1 ", quantity = "6", expirationDate = "2027-06-30", manufacturingDate = "2026-12-01" },
                new { code = "L2", quantity = "4", expirationDate = "2027-01-31" },
            },
        }));
        var draft = (await Api.Get("/v1/purchase-receipts/" + id, o)).Expect(200);
        Assert.Equal("L1", draft.S("items.0.lots.0.code"));
        Assert.Equal("6.0000", draft.S("items.0.lots.0.quantity"));
        Assert.Equal("2027-01-31", draft.S("items.0.lots.1.expirationDate"));
        (await Action($"/v1/purchase-receipts/{id}/confirm", o)).Expect(200);

        // Where they are: the first to expire first
        var lots = (await Api.Get("/v1/stock/lots?productId=" + p, o)).Expect(200);
        Assert.Equal(["L2", "L1"], lots.All("code"));
        Assert.Equal("6.0000", lots.S("1.quantity"));
        Assert.Equal("lot", lots.S("1.kind"));
        Assert.Equal("2026-12-01", lots.S("1.manufacturingDate"));
        Assert.Equal(from, lots.S("1.balances.0.warehouseId"));
        Assert.Equal("false", lots.S("1.expired"));
        Assert.Single((await Api.Get("/v1/stock/lots?expiresBefore=2027-02-01", o)).Expect(200).AsArray());
        Assert.Equal(2, (await Api.Get("/v1/stock/lots?q=vac", o)).Expect(200).AsArray().Count);
        var l1 = (await LotOf(o, p, "L1")).S("id");
        // The movement of the purchase says its lots
        var purchase = (await Api.Get("/v1/stock/movements?sourceId=" + id, o)).Expect(200);
        Assert.Equal(["L1", "L2"], purchase[0]!["lots"].All("code"));

        // A transfer moves the lots it names
        var transfer = await Api.Create(o, "/v1/stock/transfers", new
        {
            fromWarehouseId = from, toWarehouseId = vitrine, items = new[] { new { productId = p, quantity = "2" } },
        });
        (await Action($"/v1/stock/transfers/{transfer}/complete", o)).Invalid("items[0].lots");
        var body = (await Api.Get("/v1/stock/transfers/" + transfer, o)).Expect(200).AsObject();
        body["items"] = Node(new[] { new { productId = p, quantity = "2", lots = new[] { new { code = "L1", quantity = "2" } } } });
        (await Api.Put("/v1/stock/transfers/" + transfer, body, o)).Expect(204);
        (await Action($"/v1/stock/transfers/{transfer}/complete", o)).Expect(200);
        Assert.Single((await Api.Get("/v1/stock/lots?warehouseId=" + vitrine, o)).Expect(200).AsArray());

        // A sale takes the lots of its items, as much as each has
        var account = (await Api.Get("/v1/payment-methods?kind=cash", o)).Expect(200)[0].S("financialAccountId");
        (await Api.Post("/v1/cash-sessions/open", new { storeId = store, financialAccountId = account, openingAmount = "0" }, o)).Expect(201);
        var customer = await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Maria", isCustomer = true });
        var cash = (await Api.Get("/v1/payment-methods?kind=cash", o)).Expect(200)[0].S("id");
        JsonObject Sale(params object[] lots) => new()
        {
            ["storeId"] = store, ["customerId"] = customer, ["complete"] = true,
            ["items"] = Node(new[] { new { productId = p, quantity = "3", lots } }),
            ["payments"] = Node(new[] { new { paymentMethodId = cash, amount = "60" } }),
        };
        (await Api.Post("/v1/sales-orders", Sale(), o)).Invalid("items[0].lots");
        (await Api.Post("/v1/sales-orders", Sale(new { code = "L2", quantity = "3" }, new { code = "X9", quantity = "0" }), o))
            .Invalid("items[0].lots[1].quantity");
        (await Api.Post("/v1/sales-orders", Sale(new { code = "X9", quantity = "3" }), o)).Invalid("items[0].lots[0].code");
        // L1 has 4 in the first warehouse: 3 go, and 1 stays
        var sold = await Api.Create(o, "/v1/sales-orders", Sale(new { code = "L1", quantity = "3" }));
        var again = (await Api.Post("/v1/sales-orders", Sale(new { code = "L1", quantity = "3" }), o)).Problem(409, "insufficient_stock");
        Assert.NotNull(again["errors"]!["items[0].lots[0]"]);

        var located = (await Api.Get("/v1/stock/lots/" + l1, o)).Expect(200);
        Assert.Equal("3.0000", located.S("quantity"));
        Assert.Equal(["D01", "D02"], located["balances"].All("warehouseCode"));
        Assert.Equal(["1.0000", "2.0000"], located["balances"].All("quantity"));

        // The path: from the supplier to the customer
        var trace = (await Api.Get($"/v1/stock/lots/{l1}/trace", o)).Expect(200);
        Assert.Equal("L1", trace.S("lot.code"));
        var events = trace["events"];
        Assert.Equal(["purchase", "transfer_out", "transfer_in", "sale"], events.All("reason"));
        Assert.Equal(["6.0000", "2.0000", "2.0000", "3.0000"], events.All("quantity"));
        Assert.Equal("supplier", events.S("0.partnerRole"));
        Assert.Equal("Fornecedor", events.S("0.partnerName"));
        Assert.Equal("REC-000002", events.S("0.documentCode"));
        Assert.Equal("TRF-000001", events.S("1.documentCode"));
        Assert.Equal("customer", events.S("3.partnerRole"));
        Assert.Equal(customer, events.S("3.partnerId"));
        Assert.Equal("Maria", events.S("3.partnerName"));
        Assert.Equal(sold, events.S("3.sourceId"));

        // A cancelled sale brings its lots back
        (await Api.Post($"/v1/sales-orders/{sold}/cancel", new { reason = "Devolução" }, o)).Expect(200);
        Assert.Equal("6.0000", (await Api.Get("/v1/stock/lots/" + l1, o)).Expect(200).S("quantity"));
        Assert.Equal(["purchase", "transfer_out", "transfer_in", "sale", "sale_return"],
            (await Api.Get($"/v1/stock/lots/{l1}/trace", o)).Expect(200)["events"].All("reason"));
        // An expiration date is not changed by another entry
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = from, reason = "adjustment",
            items = new[] { new { productId = p, direction = "in", quantity = "1", lots = new[] { new { code = "L1", expirationDate = "2028-01-01" } } } },
        }, o)).Invalid("items[0].lots[0].expirationDate");
        (await Api.Get("/v1/stock/lots/" + Values.UuidV7(), o)).Problem(404, "not_found");
        (await Api.Get("/v1/stock/lots?kind=box", o)).Problem(400, "bad_request");
    }

    [Fact]
    public async Task ASerialNumberIsOneUnitInOnePlace()
    {
        var o = await Api.SignUp("Loja A");
        var warehouse = await DefaultWarehouse(o);
        var p = await Product(o, "CEL", "serial");
        Task<Reply> Initial(string quantity, params object[] lots) => Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = warehouse, reason = "initial", items = new[] { new { productId = p, quantity, unitCost = "500", lots } },
        }, o);
        (await Initial("2", new { code = "SN1" })).Invalid("items[0].lots");
        (await Initial("2", new { code = "SN1", quantity = "2" })).Invalid("items[0].lots[0].quantity");
        (await Initial("2", new { code = "SN1" }, new { code = "SN2" })).Expect(201);
        // A serial in stock does not enter again
        (await Initial("1", new { code = "SN1" })).Invalid("items[0].lots[0].code");
        // A serial product sells no fraction, and keeps its tracking while it has stock
        var body = (await Api.Get("/v1/products/" + p, o)).Expect(200).AsObject();
        body["allowFraction"] = true;
        (await Api.Put("/v1/products/" + p, body, o)).Invalid("tracking");
        body["allowFraction"] = false;
        body["tracking"] = "none";
        (await Api.Put("/v1/products/" + p, body, o)).Invalid("tracking");
        var service = await Api.Create(o, "/v1/products", new { sku = "SRV", name = "Serviço", kind = "service", unitId = await Unit(o), tracking = "serial" });
        Assert.Equal("none", (await Api.Get("/v1/products/" + service, o)).Expect(200).S("tracking"));
        (await Api.Post("/v1/products", new { sku = "NS", name = "Sem estoque", unitId = await Unit(o), controlsStock = false, tracking = "lot" }, o))
            .Invalid("tracking");
        // Counted by an adjustment with the serials, not by a count
        (await Api.Post("/v1/inventory-counts", new { warehouseId = warehouse, scope = "selected", items = new[] { new { productId = p } } }, o))
            .Invalid("items[0].productId");

        // The part of a service order leaves with its serial number
        var customer = await Api.Create(o, "/v1/partners", new { personType = "individual", name = "Carlos", phone = "11999990000" });
        var order = await Api.Create(o, "/v1/service-orders", new JsonObject
        {
            ["customerId"] = customer, ["storeId"] = await Store(o), ["reportedIssue"] = "Não liga",
            ["equipments"] = new JsonArray(new JsonObject { ["equipmentType"] = "Celular", ["model"] = "X10" }),
            ["items"] = Node(new[] { new { productId = p, quantity = "1", lots = new[] { new { code = "SN2" } } } }),
        });
        (await Api.Post($"/v1/service-orders/{order}/status", new { status = "in_progress" }, o)).Expect(200);
        (await Api.Post($"/v1/service-orders/{order}/complete", new { solution = "Troca do aparelho" }, o)).Expect(200);
        var sn2 = await LotOf(o, p, "SN2");
        Assert.Equal("0.0000", sn2.S("quantity"));
        Assert.Empty(sn2["balances"]!.AsArray());
        Assert.Single((await Api.Get($"/v1/stock/lots?inStock=true&productId={p}", o)).Expect(200).AsArray());
        var trace = (await Api.Get($"/v1/stock/lots/{sn2.S("id")}/trace", o)).Expect(200);
        Assert.Equal(["initial", "service_order"], trace["events"].All("reason"));
        Assert.Equal("OS-000001", trace.S("events.1.documentCode"));
        Assert.Equal("customer", trace.S("events.1.partnerRole"));
        Assert.Equal("Carlos", trace.S("events.1.partnerName"));
        Assert.Equal("manual", trace.S("events.0.sourceType"));
        Assert.Equal("null", trace.S("events.0.partnerRole"));

        // A manual entry is reversed with its serials
        var moved = (await Initial("1", new { code = "SN3" })).Expect(201);
        (await Action($"/v1/stock/movements/{moved.S("movements.0.id")}/reverse", o)).Expect(200);
        Assert.Equal("0.0000", (await LotOf(o, p, "SN3")).S("quantity"));
        // Once out, a serial number may come back (a return, an exchange)
        (await Initial("1", new { code = "SN3" })).Expect(201);
        Assert.Equal("1.0000", (await LotOf(o, p, "SN3")).S("quantity"));
        // Another company sees nothing of them
        var b = await Api.SignUp("Loja B");
        Assert.Empty((await Api.Get("/v1/stock/lots", b)).Expect(200).AsArray());
        (await Api.Get($"/v1/stock/lots/{sn2.S("id")}/trace", b)).Problem(404, "not_found");
    }
}
