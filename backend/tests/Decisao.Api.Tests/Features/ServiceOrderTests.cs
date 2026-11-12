using System.Text.Json.Nodes;
using Decisao.Api.Tests.Infrastructure;

namespace Decisao.Api.Tests.Features;

/// <summary>Service orders: the states, their stock and money (04 §9, §11.4)</summary>
[Collection("api")]
public sealed class ServiceOrderTests(ApiFixture fixture)
{
    private TestApi Api => fixture.Api;

    private async Task<string> Unit(Session o, string code) => (await Api.Get("/v1/units?code=" + code, o)).Expect(200)[0].S("id");

    /// <summary>A part with 5 in stock at cost 20, sold for 50</summary>
    private async Task<string> Part(Session o)
    {
        var id = await Api.Create(o, "/v1/products", new { sku = "TELA", name = "Tela", unitId = await Unit(o, "UN"), salePrice = "50" });
        var warehouse = (await Api.Get("/v1/warehouses?isDefault=true", o)).Expect(200)[0].S("id");
        (await Api.Post("/v1/stock/adjustments", new
        {
            warehouseId = warehouse, reason = "initial", items = new[] { new { productId = id, quantity = "5", unitCost = "20" } },
        }, o)).Expect(201);
        return id;
    }

    private async Task<string> Labor(Session o) => await Api.Create(o, "/v1/products", new
    {
        sku = "MAO", name = "Mão de obra", kind = "service", unitId = await Unit(o, "HR"), salePrice = "80",
    });

    private Task<string> Customer(Session o) =>
        Api.Create(o, "/v1/partners", new { personType = "individual", name = "Carlos", phone = "11999990000" });

    private async Task<JsonObject> Order(Session o, string customer, params object[] items) => new()
    {
        ["customerId"] = customer, ["storeId"] = (await Api.Get("/v1/stores", o)).Expect(200)[0].S("id"), ["reportedIssue"] = "Não liga",
        ["equipments"] = new JsonArray(new JsonObject
        {
            ["equipmentType"] = "Celular", ["model"] = "X10", ["serialNumber"] = "SN-123", ["passwordHint"] = "1234",
        }),
        ["items"] = System.Text.Json.JsonSerializer.SerializeToNode(items),
    };

    private async Task MoveTo(Session o, string id, string to, int expected) =>
        (await Api.Post($"/v1/service-orders/{id}/status", new { status = to }, o)).Expect(expected);

    private Task<Reply> Act(Session o, string id, string action, object body) => Api.Post($"/v1/service-orders/{id}/{action}", body, o);

    private async Task<JsonNode> Balance(Session o, string product) => (await Api.Get("/v1/stock/balances?productId=" + product, o)).Expect(200);

    private async Task<JsonNode> Summary(Session o, string partner) => (await Api.Get($"/v1/partners/{partner}/summary", o)).Expect(200);

    [Fact]
    public async Task AnOrderGoesFromOpenToDelivered()
    {
        var o = await Api.SignUp("Loja A");
        var p = await Part(o);
        var c = await Customer(o);
        var id = await Api.Create(o, "/v1/service-orders", await Order(o, c,
            new { productId = p, quantity = "1" }, new { productId = await Labor(o), quantity = "1.5" }));
        var order = (await Api.Get("/v1/service-orders/" + id, o)).Expect(200);
        Assert.Equal("OS-000001", order.S("code"));
        Assert.Equal("open", order.S("status"));
        Assert.Equal("Carlos", order.S("contactName"));
        Assert.Equal(["product", "service"], order["items"].All("kind"));
        Assert.Equal("50.00", order.S("subtotalProducts"));
        Assert.Equal("120.00", order.S("subtotalServices"));
        Assert.Equal("170.00", order.S("total"));
        Assert.Equal(["open"], order["history"].All("toStatus"));
        await MoveTo(o, id, "diagnosing", 200);
        await MoveTo(o, id, "awaiting_approval", 200);
        // approved only by the customer's answer
        await MoveTo(o, id, "in_progress", 409);
        var approved = (await Act(o, id, "approval", new { approved = true, approvedByName = "Carlos", channel = "whatsapp" })).Expect(200);
        Assert.Equal("approved", approved.S("status"));
        Assert.Equal("approved", approved.S("approvalStatus"));
        // At work, the part is reserved; completed, it leaves the stock
        await MoveTo(o, id, "in_progress", 200);
        Assert.Equal("4.0000", (await Balance(o, p))[0].S("available"));
        (await Act(o, id, "complete", new { })).Invalid("solution");
        var completed = (await Act(o, id, "complete", new { solution = "Troca da tela", warrantyDays = 30 })).Expect(200);
        Assert.Equal("completed", completed.S("status"));
        Assert.Equal(System.Text.Json.JsonValueKind.String, completed["warrantyUntil"]!.GetValueKind());
        Assert.Equal("true", completed["items"]![0].S("stockApplied"));
        Assert.Equal("20.0000", completed["items"]![0].S("unitCost"));
        var stock = await Balance(o, p);
        Assert.Equal("4.0000", stock[0].S("quantity"));
        Assert.Equal("0.0000", stock[0].S("reserved"));
        // Delivered with the payments covering the total; services weigh more
        var pix = (await Api.Get("/v1/payment-methods?kind=pix", o)).Expect(200)[0].S("id");
        (await Act(o, id, "deliver", new { payments = new[] { new { paymentMethodId = pix, amount = "100" } } })).Expect(422);
        var delivered = (await Act(o, id, "deliver", new { payments = new[] { new { paymentMethodId = pix, amount = "170" } } })).Expect(200);
        Assert.Equal("delivered", delivered.S("status"));
        Assert.Equal("170.00", delivered.S("paidAmount"));
        Assert.Equal(["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "completed", "delivered"],
            delivered["history"].All("toStatus"));
        var titles = (await Api.Get("/v1/financial-titles?sourceType=service_order", o)).Expect(200);
        Assert.Equal((await Api.Get("/v1/financial-categories?code=1.02", o)).Expect(200)[0].S("id"), titles[0].S("categoryId"));
        Assert.Equal("paid", titles[0].S("status"));
        await MoveTo(o, id, "in_progress", 409);
        var summary = await Summary(o, c);
        Assert.Equal("0", summary.S("openServiceOrders"));
        Assert.Equal("0.00", summary.S("openReceivable"));
    }

    [Fact]
    public async Task ARejectedQuoteIsCompletedWithTheDiagnosis()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/service-orders", await Order(o, await Customer(o)));
        await MoveTo(o, id, "diagnosing", 200);
        await MoveTo(o, id, "awaiting_approval", 200);
        var rejected = (await Act(o, id, "approval", new { approved = false })).Expect(200);
        Assert.Equal("awaiting_approval", rejected.S("status"));
        Assert.Equal("rejected", rejected.S("approvalStatus"));
        Assert.Equal("completed", (await Act(o, id, "complete", new { diagnosis = "Placa queimada" })).Expect(200).S("status"));
        // Nothing to charge: delivered without payments
        Assert.Equal("delivered", (await Act(o, id, "deliver", new { })).Expect(200).S("status"));
    }

    [Fact]
    public async Task ReopeningAndCancellingGiveThePartsBack()
    {
        var o = await Api.SignUp("Loja A");
        var p = await Part(o);
        var id = await Api.Create(o, "/v1/service-orders", await Order(o, await Customer(o), new { productId = p, quantity = "2" }));
        await MoveTo(o, id, "in_progress", 200);
        (await Act(o, id, "complete", new { solution = "Feito" })).Expect(200);
        Assert.Equal("3.0000", (await Balance(o, p))[0].S("available"));
        // Reopened: the parts come back and are reserved again
        await MoveTo(o, id, "in_progress", 200);
        var stock = await Balance(o, p);
        Assert.Equal("5.0000", stock[0].S("quantity"));
        Assert.Equal("2.0000", stock[0].S("reserved"));
        // Items change while at work; the reservation follows
        var changed = (await Api.Put($"/v1/service-orders/{id}/items", new { items = new[] { new { productId = p, quantity = "1" } } }, o))
            .Expect(200);
        Assert.Equal("50.00", changed.S("total"));
        Assert.Equal("4.0000", (await Balance(o, p))[0].S("available"));
        var cancelled = (await Act(o, id, "cancel", new { reason = "Cliente desistiu" })).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal("false", cancelled.S("stockReserved"));
        Assert.Equal("5.0000", (await Balance(o, p))[0].S("available"));
        Assert.Equal(["service_order_return", "service_order"], (await Api.Get("/v1/stock/movements?sourceId=" + id, o)).Expect(200).All("reason"));
    }

    [Fact]
    public async Task APaymentTermMakesAnOpenReceivable()
    {
        var o = await Api.SignUp("Loja A");
        var c = await Customer(o);
        var id = await Api.Create(o, "/v1/service-orders", await Order(o, c, new { productId = await Labor(o), quantity = "1" }));
        await MoveTo(o, id, "in_progress", 200);
        (await Act(o, id, "complete", new { solution = "Feito" })).Expect(200);
        (await Act(o, id, "deliver", new { })).Invalid("payments");
        var term = (await Api.Get("/v1/payment-terms?name=30/60", o)).Expect(200)[0].S("id");
        (await Act(o, id, "deliver", new { paymentTermId = term })).Expect(200);
        var installments = (await Api.Get("/v1/financial-installments?partnerId=" + c, o)).Expect(200);
        Assert.Equal(["40.00", "40.00"], installments.All("amount"));
        Assert.Equal(["open", "open"], installments.All("status"));
        Assert.Equal("80.00", (await Summary(o, c)).S("openReceivable"));
    }

    [Fact]
    public async Task EachOneSeesTheirOrders()
    {
        var o = await Api.SignUp("Loja A");
        var technician = await Api.Member(o, "technician");
        var other = await Api.Member(o, "technician");
        var seller = await Api.Member(o, "seller");
        var id = await Api.Create(seller, "/v1/service-orders", await Order(seller, await Customer(o)));
        var assign = new { technicianId = technician.Auth.S("user.id") };
        (await Act(o, id, "assign", assign)).Expect(200);
        (await Act(seller, id, "assign", assign)).Expect(403);
        // The technician sees the password; the seller who opened it does not; another technician not at all
        var path = "/v1/service-orders/" + id;
        Assert.Equal("1234", (await Api.Get(path, technician)).Expect(200)["equipments"]![0].S("passwordHint"));
        Assert.Equal("null", (await Api.Get(path, seller)).Expect(200)["equipments"]![0].S("passwordHint"));
        (await Api.Get(path, other)).Expect(404);
        Assert.Empty((await Api.Get("/v1/service-orders", other)).Expect(200).AsArray());
        static string Open(JsonNode board) => board.AsArray().First(c => c.S("status") == "open").S("count");
        Assert.Equal("1", Open((await Api.Get("/v1/service-orders/board", technician)).Expect(200)));
        Assert.Equal("0", Open((await Api.Get("/v1/service-orders/board", other)).Expect(200)));
    }

    [Fact]
    public async Task OrdersAreSearchedByTheEquipment()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/service-orders", await Order(o, await Customer(o)));
        foreach (var (q, expected) in new[] { ("sn-12", new[] { id }), ("carl", new[] { id }), ("nada", Array.Empty<string>()) })
        {
            Assert.Equal(expected, (await Api.Get("/v1/service-orders?q=" + q, o)).Expect(200).All("id"));
        }
        var changed = (await Api.Put($"/v1/service-orders/{id}/equipments", new
        {
            equipments = new[] { new { equipmentType = "Notebook", serialNumber = "ABC" } },
        }, o)).Expect(200);
        Assert.Equal(["Notebook"], changed["equipments"].All("equipmentType"));
        var print = (await Api.Get($"/v1/service-orders/{id}/print", o)).Expect(200);
        Assert.Equal("Carlos", print.S("customer.name"));
        Assert.Equal("OS-000001", print.S("order.code"));
    }

    [Fact]
    public async Task TheCustomerSignsOnDelivery()
    {
        var o = await Api.SignUp("Loja A");
        var id = await Api.Create(o, "/v1/service-orders", await Order(o, await Customer(o)));
        var signed = (await Api.Put($"/v1/service-orders/{id}/signature", Uploads.Image("tecnico.png", "kind", "technician"), o)).Expect(200);
        Assert.StartsWith("memory://", signed.S("technicianSignatureUrl"));
        (await Api.Put($"/v1/service-orders/{id}/signature", Uploads.Image("x.png", "kind", "outro"), o)).Invalid("kind");
        await MoveTo(o, id, "in_progress", 200);
        (await Act(o, id, "complete", new { solution = "Feito" })).Expect(200);
        (await Act(o, id, "deliver", new { signature = "não é base64!" })).Invalid("signature");
        var signature = "data:image/png;base64," + Convert.ToBase64String(Uploads.Png());
        var delivered = (await Act(o, id, "deliver", new { signature })).Expect(200);
        Assert.Equal("delivered", delivered.S("status"));
        Assert.StartsWith("memory://", delivered.S("customerSignatureUrl"));
        Assert.Contains("update", (await Api.Get($"/v1/service-orders/{id}/revisions", o)).Expect(200).All("type"));
    }
}
