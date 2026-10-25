using System.Net.Http.Headers;
using Decisao.Api.Tests.Registers;
using Decisao.Api.Tests.Support;

namespace Decisao.Api.Tests.Service;

// Service orders: the states, their stock and money (04 §9, §11.4)
public sealed class ServiceOrderTest(ApiFactory factory) : ApiTest(factory)
{
    // A part with 5 in stock at cost 20, sold for 50
    private async Task<string> Part(Session owner)
    {
        var id = await Create(owner, "/v1/products", new { sku = "TELA", name = "Tela", unitId = await UnitId(owner), salePrice = "50" });
        await Adjust(owner, await DefaultWarehouse(owner), "initial", new { productId = id, quantity = "5", unitCost = "20" });
        return id;
    }

    private async Task<string> Labor(Session owner) =>
        await Create(owner, "/v1/products", new { sku = "MAO", name = "Mão de obra", kind = "service", unitId = await UnitId(owner, "HR"), salePrice = "80" });

    private Task<string> Customer(Session owner) =>
        Create(owner, "/v1/partners", new { personType = "individual", name = "Carlos", phone = "11999990000" });

    private async Task<Dictionary<string, object?>> Order(Session owner, string customer, params object[] items) => new()
    {
        ["customerId"] = customer,
        ["storeId"] = await Store(owner),
        ["reportedIssue"] = "Não liga",
        ["equipments"] = new[] { new { equipmentType = "Celular", model = "X10", serialNumber = "SN-123", passwordHint = "1234" } },
        ["items"] = items,
    };

    private async Task Status(Session session, string id, string status, int expected) =>
        (await Api.Post($"/v1/service-orders/{id}/status", new { status }, session)).Expect(expected);

    private async Task<string?> Available(Session owner, string product) =>
        (await Api.Get("/v1/stock/balances?productId=" + product, owner)).Expect(200).S("[0].available");

    [Fact]
    public async Task AnOrderGoesFromOpenToDelivered()
    {
        var owner = await Api.Signup("Loja A");
        var part = await Part(owner);
        var customer = await Customer(owner);
        var id = await Create(owner, "/v1/service-orders", await Order(owner, customer,
            new { productId = part, quantity = "1" }, new { productId = await Labor(owner), quantity = "1.5" }));
        var order = (await Api.Get("/v1/service-orders/" + id, owner)).Expect(200);
        Assert.Equal("OS-000001", order.S("code"));
        Assert.Equal("open", order.S("status"));
        Assert.Equal("Carlos", order.S("contactName"));
        Assert.Equal(["product", "service"], order["items"].All("kind"));
        Assert.Equal("50.00", order.S("subtotalProducts"));
        Assert.Equal("120.00", order.S("subtotalServices"));
        Assert.Equal("170.00", order.S("total"));
        Assert.Equal(["open"], order["history"].All("toStatus"));
        await Status(owner, id, "diagnosing", 200);
        await Status(owner, id, "awaiting_approval", 200);
        // approved only by the customer's answer
        await Status(owner, id, "in_progress", 409);
        var approved = (await Api.Post($"/v1/service-orders/{id}/approval", new { approved = true, approvedByName = "Carlos", channel = "whatsapp" },
            owner)).Expect(200);
        Assert.Equal("approved", approved.S("status"));
        Assert.Equal("approved", approved.S("approvalStatus"));
        // At work, the part is reserved; completed, it leaves the stock
        await Status(owner, id, "in_progress", 200);
        Assert.Equal("4.0000", await Available(owner, part));
        Invalid(await Api.Post($"/v1/service-orders/{id}/complete", new { }, owner), "solution");
        var completed = (await Api.Post($"/v1/service-orders/{id}/complete", new { solution = "Troca da tela", warrantyDays = 30 }, owner)).Expect(200);
        Assert.Equal("completed", completed.S("status"));
        Assert.NotNull(completed.S("warrantyUntil"));
        Assert.Equal("True", completed.S("items[0].stockApplied"));
        Assert.Equal("20.0000", completed.S("items[0].unitCost"));
        var balance = (await Api.Get("/v1/stock/balances?productId=" + part, owner)).Expect(200);
        Assert.Equal("4.0000", balance.S("[0].quantity"));
        Assert.Equal("0.0000", balance.S("[0].reserved"));
        // Delivered with the payments covering the total; services weigh more
        var pix = await Method(owner, "pix");
        (await Api.Post($"/v1/service-orders/{id}/deliver", new { payments = new[] { new { paymentMethodId = pix, amount = "100" } } }, owner)).Expect(422);
        var delivered = (await Api.Post($"/v1/service-orders/{id}/deliver", new { payments = new[] { new { paymentMethodId = pix, amount = "170" } } },
            owner)).Expect(200);
        Assert.Equal("delivered", delivered.S("status"));
        Assert.Equal("170.00", delivered.S("paidAmount"));
        Assert.Equal(["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "completed", "delivered"], delivered["history"].All("toStatus"));
        var services = (await Api.Get("/v1/financial-categories?code=1.02", owner)).Expect(200).S("[0].id");
        var titles = (await Api.Get("/v1/financial-titles?sourceType=service_order", owner)).Expect(200);
        Assert.Equal(services, titles.S("[0].categoryId"));
        Assert.Equal("paid", titles.S("[0].status"));
        await Status(owner, id, "in_progress", 409);
        var summary = (await Api.Get($"/v1/partners/{customer}/summary", owner)).Expect(200);
        Assert.Equal("0", summary.S("openServiceOrders"));
        Assert.Equal("0.00", summary.S("openReceivable"));
    }

    [Fact]
    public async Task ARejectedQuoteIsCompletedWithTheDiagnosis()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/service-orders", await Order(owner, await Customer(owner)));
        await Status(owner, id, "diagnosing", 200);
        await Status(owner, id, "awaiting_approval", 200);
        var rejected = (await Api.Post($"/v1/service-orders/{id}/approval", new { approved = false }, owner)).Expect(200);
        Assert.Equal("awaiting_approval", rejected.S("status"));
        Assert.Equal("rejected", rejected.S("approvalStatus"));
        Assert.Equal("completed", (await Api.Post($"/v1/service-orders/{id}/complete", new { diagnosis = "Placa queimada" }, owner)).Expect(200).S("status"));
        // Nothing to charge: delivered without payments
        Assert.Equal("delivered", (await Api.Post($"/v1/service-orders/{id}/deliver", new { }, owner)).Expect(200).S("status"));
    }

    [Fact]
    public async Task ReopeningAndCancellingGiveThePartsBack()
    {
        var owner = await Api.Signup("Loja A");
        var part = await Part(owner);
        var id = await Create(owner, "/v1/service-orders", await Order(owner, await Customer(owner), new { productId = part, quantity = "2" }));
        await Status(owner, id, "in_progress", 200);
        (await Api.Post($"/v1/service-orders/{id}/complete", new { solution = "Feito" }, owner)).Expect(200);
        Assert.Equal("3.0000", await Available(owner, part));
        // Reopened: the parts come back and are reserved again
        await Status(owner, id, "in_progress", 200);
        var balance = (await Api.Get("/v1/stock/balances?productId=" + part, owner)).Expect(200);
        Assert.Equal("5.0000", balance.S("[0].quantity"));
        Assert.Equal("2.0000", balance.S("[0].reserved"));
        // Items change while at work; the reservation follows
        Assert.Equal("50.00", (await Api.Put($"/v1/service-orders/{id}/items", new { items = new[] { new { productId = part, quantity = "1" } } }, owner))
            .Expect(200).S("total"));
        Assert.Equal("4.0000", await Available(owner, part));
        var cancelled = (await Api.Post($"/v1/service-orders/{id}/cancel", new { reason = "Cliente desistiu" }, owner)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        Assert.Equal("False", cancelled.S("stockReserved"));
        Assert.Equal("5.0000", await Available(owner, part));
        Assert.Equal(["service_order_return", "service_order"], (await Api.Get("/v1/stock/movements?sourceId=" + id, owner)).Expect(200).All("reason"));
    }

    [Fact]
    public async Task APaymentTermMakesAnOpenReceivable()
    {
        var owner = await Api.Signup("Loja A");
        var customer = await Customer(owner);
        var id = await Create(owner, "/v1/service-orders", await Order(owner, customer, new { productId = await Labor(owner), quantity = "1" }));
        await Status(owner, id, "in_progress", 200);
        (await Api.Post($"/v1/service-orders/{id}/complete", new { solution = "Feito" }, owner)).Expect(200);
        Invalid(await Api.Post($"/v1/service-orders/{id}/deliver", new { }, owner), "payments");
        var term = (await Api.Get("/v1/payment-terms?name=30/60", owner)).Expect(200).S("[0].id");
        (await Api.Post($"/v1/service-orders/{id}/deliver", new { paymentTermId = term }, owner)).Expect(200);
        var installments = (await Api.Get("/v1/financial-installments?partnerId=" + customer, owner)).Expect(200);
        Assert.Equal(["40.00", "40.00"], installments.All("amount"));
        Assert.Equal(["open", "open"], installments.All("status"));
        Assert.Equal("80.00", (await Api.Get($"/v1/partners/{customer}/summary", owner)).Expect(200).S("openReceivable"));
    }

    [Fact]
    public async Task EachOneSeesTheirOrders()
    {
        var owner = await Api.Signup("Loja A");
        var technician = await Api.Member(owner, "technician");
        var other = await Api.Member(owner, "technician");
        var seller = await Api.Member(owner, "seller");
        var id = await Create(seller, "/v1/service-orders", await Order(seller, await Customer(owner)));
        (await Api.Post($"/v1/service-orders/{id}/assign", new { technicianId = technician.UserId }, owner)).Expect(200);
        (await Api.Post($"/v1/service-orders/{id}/assign", new { technicianId = technician.UserId }, seller)).Expect(403);
        // The technician sees the password; the seller who opened it does not; another technician not at all
        Assert.Equal("1234", (await Api.Get("/v1/service-orders/" + id, technician)).Expect(200).S("equipments[0].passwordHint"));
        Assert.Null((await Api.Get("/v1/service-orders/" + id, seller)).Expect(200).S("equipments[0].passwordHint"));
        (await Api.Get("/v1/service-orders/" + id, other)).Expect(404);
        Assert.Empty((await Api.Get("/v1/service-orders", other)).Expect(200).AsArray());
        Assert.Equal("1", (await Api.Get("/v1/service-orders/board", technician)).Expect(200).Find("status", "open").S("count"));
        Assert.Equal("0", (await Api.Get("/v1/service-orders/board", other)).Expect(200).Find("status", "open").S("count"));
    }

    [Fact]
    public async Task OrdersAreSearchedByTheEquipment()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/service-orders", await Order(owner, await Customer(owner)));
        Assert.Equal([id], (await Api.Get("/v1/service-orders?q=sn-12", owner)).Expect(200).All("id"));
        Assert.Equal([id], (await Api.Get("/v1/service-orders?q=carl", owner)).Expect(200).All("id"));
        Assert.Empty((await Api.Get("/v1/service-orders?q=nada", owner)).Expect(200).AsArray());
        Assert.Equal(["Notebook"], (await Api.Put($"/v1/service-orders/{id}/equipments",
            new { equipments = new[] { new { equipmentType = "Notebook", serialNumber = "ABC" } } }, owner)).Expect(200)["equipments"].All("equipmentType"));
        var print = (await Api.Get($"/v1/service-orders/{id}/print", owner)).Expect(200);
        Assert.Equal("Carlos", print.S("customer.name"));
        Assert.Equal("OS-000001", print.S("order.code"));
    }

    [Fact]
    public async Task TheCustomerSignsOnDelivery()
    {
        var owner = await Api.Signup("Loja A");
        var id = await Create(owner, "/v1/service-orders", await Order(owner, await Customer(owner)));
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(RegistersTest.Png());
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "tecnico.png");
        form.Add(new StringContent("technician"), "kind");
        Assert.NotNull((await Api.Send(HttpMethod.Put, $"/v1/service-orders/{id}/signature", null, owner.AccessToken, r => r.Content = form))
            .Expect(200).S("technicianSignatureUrl"));
        await Status(owner, id, "in_progress", 200);
        (await Api.Post($"/v1/service-orders/{id}/complete", new { solution = "Feito" }, owner)).Expect(200);
        var delivered = (await Api.Post($"/v1/service-orders/{id}/deliver",
            new { signature = "data:image/png;base64," + Convert.ToBase64String(RegistersTest.Png()) }, owner)).Expect(200);
        Assert.Equal("delivered", delivered.S("status"));
        Assert.NotNull(delivered.S("customerSignatureUrl"));
        Assert.Contains("update", (await Api.Get($"/v1/service-orders/{id}/revisions", owner)).Expect(200).All("type"));
    }
}
