using System.Text.Json.Nodes;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

/// <summary>Service orders: the states, their stock and money (04 §9, §11.4)</summary>
[Collection("api")]
public sealed partial class ServiceOrderTests(ApiFixture fixture)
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
        // The opening hours of the store go on the print; up to 500 characters
        var store = (await Api.Get("/v1/stores", o)).Expect(200).S("0.id");
        Assert.Equal(422, (await Api.Put("/v1/stores/" + store, new { name = "Matriz", openingHours = new string('x', 501) }, o)).Status);
        (await Api.Put("/v1/stores/" + store, new { name = "Matriz", openingHours = "Seg a sex, 8h às 18h" }, o)).Expect(204);
        var print = (await Api.Get($"/v1/service-orders/{id}/print", o)).Expect(200);
        Assert.Equal("Carlos", print.S("customer.name"));
        Assert.Equal("OS-000001", print.S("order.code"));
        Assert.Equal("Seg a sex, 8h às 18h", print.S("store.openingHours"));
        Assert.Null(print["store"]!["address"]);
        // The store's own address and phone go on its documents
        (await Api.Put("/v1/stores/" + store, new
        {
            name = "Matriz", phone = "1133334444", street = "Rua A", number = "10", city = "Campinas", state = "SP",
        }, o)).Expect(204);
        print = (await Api.Get($"/v1/service-orders/{id}/print", o)).Expect(200);
        Assert.Equal("Rua A, 10 — Campinas/SP", print.S("store.address"));
        Assert.Equal("1133334444", print.S("store.phone"));
    }

    /// <summary>A new service order takes the company's warranty, unless it says its own (02 §11)</summary>
    [Fact]
    public async Task ANewOrderTakesTheWarrantyOfTheCompany()
    {
        var o = await Api.SignUp("Loja A");
        (await Api.Put("/v1/companies/current/settings", new { defaultWarrantyDays = 30 }, o)).Expect(200);
        var c = await Customer(o);
        var id = await Api.Create(o, "/v1/service-orders", await Order(o, c));
        Assert.Equal("30", (await Api.Get("/v1/service-orders/" + id, o)).Expect(200).S("warrantyDays"));
        var own = await Order(o, c);
        own["warrantyDays"] = 180;
        id = await Api.Create(o, "/v1/service-orders", own);
        Assert.Equal("180", (await Api.Get("/v1/service-orders/" + id, o)).Expect(200).S("warrantyDays"));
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

    private static JsonArray Answers(params (string Question, string Answer)[] answers) =>
        new(answers.Select(a => (JsonNode)new JsonObject { ["questionId"] = a.Question, ["answer"] = a.Answer }).ToArray());

    /// <summary>The questionnaire of the opening of the service orders (04 §11.4)</summary>
    [Fact]
    public async Task TheCompanyRegistersTheQuestionsOfTheOpening()
    {
        var o = await Api.SignUp("Loja A");
        const string path = "/v1/service-order-questions";
        // A choice has 2 to 20 distinct options; the other types keep none
        (await Api.Post(path, new { question = "Cor?", answerType = "choice", options = new[] { "Preto" } }, o)).Invalid("options");
        (await Api.Post(path, new { question = "Cor?", answerType = "choice", options = new[] { "Preto", "preto" } }, o)).Invalid("options");
        (await Api.Post(path, new { question = "Cor?", answerType = "date" }, o)).Invalid("answerType");
        (await Api.Post(path, new { question = " " }, o)).Invalid("question");
        var yesNo = (await Api.Post(path, new { question = "Liga?", answerType = "yes_no", options = new[] { "x", "y" }, position = 1 }, o)).Expect(201);
        Assert.Empty(yesNo["options"]!.AsArray());
        Assert.Equal("false", yesNo.S("required"));
        Assert.Equal("true", yesNo.S("active"));
        var choice = await Api.Create(o, path, new { question = "Cor?", answerType = "choice", options = new[] { " Preto ", "Branco", "" }, position = 2 });
        Assert.Equal(["Liga?", "Cor?"], (await Api.Get(path + "?sort=position", o)).Expect(200).All("question"));
        Assert.Equal(["Preto", "Branco"], (await Api.Get($"{path}/{choice}", o)).Expect(200)["options"]!.AsArray().Select(x => (string)x!));
        // Who opens orders reads them; only who may registers them
        var seller = await Api.Member(o, "seller");
        var technician = await Api.Member(o, "technician");
        Assert.Equal(2, (await Api.Get(path, seller)).Expect(200).AsArray().Count);
        Assert.Equal(2, (await Api.Get(path, technician)).Expect(200).AsArray().Count);
        Assert.Equal(403, (await Api.Post(path, new { question = "Senha?" }, seller)).Status);
        Assert.Equal(403, (await Api.Delete($"{path}/{choice}", technician)).Status);
        var admin = await Api.Member(o, "admin");
        (await Api.Post(path, new { question = "Senha?" }, admin)).Expect(201);
        Assert.Equal(200, (await Api.Get(path + "/export", o)).Status);
    }

    [Fact]
    public async Task AnOrderIsOpenedWithTheQuestionnaire()
    {
        var o = await Api.SignUp("Loja A");
        const string questions = "/v1/service-order-questions";
        var works = await Api.Create(o, questions, new { question = "O aparelho liga?", answerType = "yes_no", required = true, position = 1 });
        var color = await Api.Create(o, questions, new { question = "Cor", answerType = "choice", options = new[] { "Preto", "Branco" }, position = 2 });
        var notes = await Api.Create(o, questions, new { question = "Observações", position = 3 });
        var c = await Customer(o);
        async Task<JsonObject> Open(JsonArray? answers)
        {
            var body = await Order(o, c);
            if (answers is not null)
            {
                body["answers"] = answers;
            }
            return body;
        }
        const string orders = "/v1/service-orders";
        // The required question must be answered; the answer of its type
        (await Api.Post(orders, await Open(Answers((color, "Preto"))), o)).Invalid("answers");
        (await Api.Post(orders, await Open(Answers((works, " "))), o)).Invalid("answers");
        (await Api.Post(orders, await Open(Answers((works, "talvez"))), o)).Invalid("answers[0].answer");
        (await Api.Post(orders, await Open(Answers((works, "sim"), (color, "Azul"))), o)).Invalid("answers[1].answer");
        (await Api.Post(orders, await Open(Answers((works, "sim"), (works, "não"))), o)).Invalid("answers[1].questionId");
        (await Api.Post(orders, await Open(Answers((works, "sim"), (c, "x"))), o)).Invalid("answers[1].questionId");
        // Kept in the order of the questionnaire, with the text and the type of the question; a
        // blank answer is dropped
        var order = (await Api.Post(orders, await Open(Answers((notes, " "), (color, "branco"), (works, "yes"))), o)).Expect(201);
        var id = order.S("id");
        Assert.Equal(["O aparelho liga?", "Cor"], order["answers"].All("question"));
        Assert.Equal(["Sim", "Branco"], order["answers"].All("answer"));
        Assert.Equal(["yes_no", "choice"], order["answers"].All("answerType"));
        Assert.Equal(["1", "2"], order["answers"].All("line"));
        // On the print too
        Assert.Equal(["Sim", "Branco"], (await Api.Get($"{orders}/{id}/print", o)).Expect(200)["order"]!["answers"].All("answer"));
        // A question changed or deactivated later leaves the answers as they were; one with
        // answers is not deleted
        (await Api.Put($"{questions}/{color}", new
        {
            question = "Cor do aparelho", answerType = "choice", options = new[] { "Preto", "Branco" }, position = 2, active = false,
        }, o)).Expect(204);
        Assert.Equal(409, (await Api.Delete($"{questions}/{color}", o)).Status);
        Assert.Equal(["O aparelho liga?", "Cor"], (await Api.Get($"{orders}/{id}", o)).Expect(200)["answers"].All("question"));
        // A PUT without answers keeps them; with answers, replaces them (an inactive question the
        // order had stays answerable, a new one is not)
        (await Api.Put($"{orders}/{id}", await Open(null), o)).Expect(204);
        var kept = (await Api.Get($"{orders}/{id}", o)).Expect(200)["answers"];
        Assert.Equal(["Sim", "Branco"], kept.All("answer"));
        Assert.Equal(["O aparelho liga?", "Cor"], kept.All("question"));
        // The same answers sent again stay as answered; a changed one takes the question as it is now
        (await Api.Put($"{orders}/{id}", await Open(Answers((works, "Sim"), (color, "Branco"))), o)).Expect(204);
        Assert.Equal(["O aparelho liga?", "Cor"], (await Api.Get($"{orders}/{id}", o)).Expect(200)["answers"].All("question"));
        (await Api.Put($"{orders}/{id}", await Open(Answers((works, "não"), (color, "Preto"), (notes, "Tela riscada"))), o)).Expect(204);
        var changed = (await Api.Get($"{orders}/{id}", o)).Expect(200)["answers"];
        Assert.Equal(["Não", "Preto", "Tela riscada"], changed.All("answer"));
        Assert.Equal(["O aparelho liga?", "Cor do aparelho", "Observações"], changed.All("question"));
        var other = await Api.Create(o, orders, await Open(Answers((works, "sim"))));
        (await Api.Put($"{orders}/{other}", await Open(Answers((works, "sim"), (color, "Preto"))), o)).Invalid("answers[1].questionId");
        // Opened offline, the required ones may be missing (the device may not have had them)
        var offline = await Open([]);
        offline["offlineAt"] = DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-ddTHH:mm:ssZ");
        var late = (await Api.Post(orders, offline, o)).Expect(201);
        Assert.Empty(late["answers"]!.AsArray());
        Assert.Equal(late.S("offlineAt"), late.S("openedAt"));
        // Without questions, an order opens as before
        var b = await Api.SignUp("Loja B");
        Assert.Empty((await Api.Post(orders, await Order(b, await Customer(b)), b)).Expect(201)["answers"]!.AsArray());
    }

    /// <summary>The contracts of the sale and of the service order (04 §8.1)</summary>
    [Fact]
    public async Task TheCompanyPersonalizesItsContracts()
    {
        var o = await Api.SignUp("Loja A");
        const string path = "/v1/contract-templates";
        // The texts of the platform and the fields of each kind
        var defaults = (await Api.Get(path + "/defaults", o)).Expect(200);
        Assert.Equal(["sale", "service_order"], defaults.All("kind"));
        Assert.Equal("Contrato de prestação de serviços", defaults.S("1.name"));
        var keys = string.Join(" ", defaults[1]!["fields"].All("key"));
        Assert.Contains("cliente.nome", keys);
        Assert.Contains("os.equipamentos", keys);
        Assert.DoesNotContain("venda.", keys);
        Assert.Contains("{{cliente.nome}}", defaults.S("1.body"));
        // One of each kind; the fields of the text are those of its kind
        (await Api.Post(path, new { kind = "rent", name = "X", body = "Y" }, o)).Invalid("kind");
        (await Api.Post(path, new { kind = "sale", name = " ", body = "Y" }, o)).Invalid("name");
        (await Api.Post(path, new { kind = "sale", name = "X", body = "De {{cliente.nome}} na {{os.numero}}" }, o)).Invalid("body");
        var id = await Api.Create(o, path, new { kind = "service_order", name = " Contrato da loja ", body = "Cliente {{ cliente.nome }}" });
        Assert.Equal("Contrato da loja", (await Api.Get($"{path}/{id}", o)).Expect(200).S("name"));
        Assert.Equal(409, (await Api.Post(path, new { kind = "service_order", name = "Outro", body = "Y" }, o)).Status);
        (await Api.Put($"{path}/{id}", new { kind = "sale", name = "X", body = "Y" }, o)).Invalid("kind");
        (await Api.Put($"{path}/{id}", new { kind = "service_order", name = "Contrato da loja", body = "Cliente {{cliente.nome}}, OS {{os.numero}}" }, o)).Expect(204);
        // Only who may sees and changes them: the admin and the manager, not the seller
        var seller = await Api.Member(o, "seller");
        Assert.Equal(403, (await Api.Get(path, seller)).Status);
        Assert.Equal(403, (await Api.Get(path + "/defaults", seller)).Status);
        var manager = await Api.Member(o, "manager");
        Assert.Single((await Api.Get(path, manager)).Expect(200).AsArray());
        // Each company has its own
        var b = await Api.SignUp("Loja B");
        Assert.Empty((await Api.Get(path, b)).Expect(200).AsArray());
        Assert.Equal(404, (await Api.Get($"{path}/{id}", b)).Status);
        // Excluded, the default is back (and it is in the trash)
        (await Api.Delete($"{path}/{id}", o)).Expect(204);
        Assert.Single((await Api.Get(path + "/trash", o)).Expect(200).AsArray());
    }

    [Fact]
    public async Task TheOrderPrintsTheContractFilled()
    {
        var o = await Api.SignUp("Loja A");
        var c = await Api.Create(o, "/v1/partners", new
        {
            personType = "individual", name = "Carlos Souza", document = "12345678909", mobile = "11987654321",
            addresses = new[] { new { street = "Rua A", number = "10", district = "Centro", city = "Campinas", state = "SP", isDefault = true } },
        });
        var order = await Api.Create(o, "/v1/service-orders", await Order(o, c));
        // The default, filled with the customer, the company and the order
        var print = (await Api.Get($"/v1/service-orders/{order}/print", o)).Expect(200);
        Assert.Equal("service_order", print.S("contract.kind"));
        Assert.Equal("Contrato de prestação de serviços", print.S("contract.name"));
        var body = print.S("contract.body");
        foreach (var want in new[]
        {
            "**Carlos Souza**", "CPF 123.456.789-09", "Rua A, 10 — Centro — Campinas/SP", "(11) 98765-4321", print.S("order.code"),
            "Celular X10 (série SN-123)", "Não liga", "90 dias",
        })
        {
            Assert.Contains(want, body);
        }
        Assert.DoesNotContain("{{", body);
        Assert.Equal("Rua A, 10 — Centro — Campinas/SP", print.S("customer.address"));
        // The company's own, as it is now; a field without a value is a line to fill by hand
        await Api.Create(o, "/v1/contract-templates", new
        {
            kind = "service_order", name = "Termo de entrada",
            body = "Eu, {{cliente.nome}} ({{cliente.email}}), deixo {{os.equipamentos}} na {{loja.nome}}.",
        });
        print = (await Api.Get($"/v1/service-orders/{order}/print", o)).Expect(200);
        Assert.Equal("Termo de entrada", print.S("contract.name"));
        var store = (await Api.Get("/v1/stores", o)).Expect(200).S("0.name");
        Assert.Equal($"Eu, Carlos Souza (________________), deixo Celular X10 (série SN-123) na {store}.", print.S("contract.body"));
        // Who prints the order prints its contract, without the permission of the templates
        var seller = await Api.Member(o, "seller");
        var mine = await Api.Create(seller, "/v1/service-orders", await Order(seller, c));
        Assert.Equal("Termo de entrada", (await Api.Get($"/v1/service-orders/{mine}/print", seller)).Expect(200).S("contract.name"));
    }

    [Fact]
    public async Task PhotosAndPdfsAreAttachedToAnOrder()
    {
        var o = await Api.SignUp("Loja A");
        var other = await Api.Member(o, "technician");
        var id = await Api.Create(o, "/v1/service-orders", await Order(o, await Customer(o)));
        var path = $"/v1/service-orders/{id}/attachments";
        var pdfBytes = "%PDF-1.4\n%%EOF\n"u8.ToArray();
        // A photo keeps a thumbnail; a PDF is kept as sent; the kind follows the content
        var photo = (await Api.Post(path, Uploads.Form(Uploads.Png(), "x.png", "image/png", "description", "Tela trincada", "fileName",
            "entrada.png"), o)).Expect(201);
        Assert.Equal("photo", photo.S("kind"));
        Assert.Equal("entrada.png", photo.S("fileName"));
        Assert.Equal("Tela trincada", photo.S("description"));
        Assert.NotEmpty(photo.S("thumbUrl"));
        var pdf = (await Api.Post(path, Uploads.Form(pdfBytes, "laudo.pdf", "application/pdf", "fileName", "laudo.pdf"), o)).Expect(201);
        Assert.Equal("document", pdf.S("kind"));
        Assert.Equal("application/pdf", pdf.S("contentType"));
        Assert.Null(pdf["thumbUrl"]);
        Assert.Equal([photo.S("id"), pdf.S("id")], (await Api.Get(path, o)).Expect(200).All("id"));
        // Neither text, nor a kind out of the list
        (await Api.Post(path, Uploads.Form("hello"u8.ToArray(), "a.txt", "text/plain"), o)).Problem(415, "unsupported_media_type");
        (await Api.Post(path, Uploads.Form(Uploads.Png(), "x.png", "image/png", "kind", "selfie"), o)).Invalid("kind");
        // Who does not see the order does not see its files either
        (await Api.Get(path, other)).Expect(404);
        (await Api.Post(path, Uploads.Form(Uploads.Png(), "x.png", "image/png"), other)).Expect(404);
        // Removed, it leaves the list; another order's attachment is not found here
        (await Api.Delete($"{path}/{pdf.S("id")}", o)).Expect(204);
        Assert.Equal([photo.S("id")], (await Api.Get(path, o)).Expect(200).All("id"));
        var second = await Api.Create(o, "/v1/service-orders", await Order(o, await Customer(o)));
        (await Api.Delete($"/v1/service-orders/{second}/attachments/{photo.S("id")}", o)).Expect(404);
        // Sent again with the id of the client (an offline retry): the same file, once
        var client = Values.UuidV7();
        var first = (await Api.Post(path, Uploads.Form(pdfBytes, "laudo.pdf", "application/pdf", "id", client, "fileName", "laudo.pdf"), o))
            .Expect(201);
        Assert.Equal(client, first.S("id"));
        Assert.Equal(client, (await Api.Post(path, Uploads.Form(pdfBytes, "laudo.pdf", "application/pdf", "id", client), o)).Expect(200).S("id"));
        Assert.Equal(2, (await Api.Get(path, o)).Expect(200).AsArray().Count);
        (await Api.Post(path, Uploads.Form(pdfBytes, "laudo.pdf", "application/pdf", "id", "nada"), o)).Problem(400, "bad_request");
        (await Api.Delete($"{path}/{client}", o)).Expect(204);
        (await Api.Post(path, Uploads.Form(pdfBytes, "laudo.pdf", "application/pdf", "id", client), o)).Expect(409);
        Assert.True(await Api.Scalar<bool>("select deleted_at is not null from attachment where tenant_id = public.core_tenant($1) and id = $2",
            o.CompanyId, Guid.Parse(client)));
        // A cancelled order takes no more files
        (await Api.Post($"/v1/service-orders/{id}/cancel", new { reason = "Desistiu" }, o)).Expect(200);
        (await Api.Post(path, Uploads.Form(Uploads.Png(), "x.png", "image/png"), o)).Problem(409, "invalid_status");
    }
}
