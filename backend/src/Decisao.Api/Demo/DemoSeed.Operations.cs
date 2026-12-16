using System.Globalization;
using System.Text.Json.Nodes;

namespace Decisao.Api.Demo;

/// <summary>The 90 days of operation: purchases, sales at both stores, service orders, the bills and what fell due</summary>
public sealed partial class DemoSeed
{
    private sealed record Operator(string User, string Store, string Warehouse);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string DateText(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>Purchases, sales at both stores and service orders, each day in its order</summary>
    private async Task Operate()
    {
        // The store opens Monday to Saturday
        var open = Enumerable.Range(-Days, Days + 1).Where(d => Day(d).DayOfWeek != DayOfWeek.Sunday).ToList();
        var purchaseDays = Enumerable.Range(0, 15).Select(i => open[i * open.Count / 15]).ToHashSet();
        // 40 service orders, 5 of them in the last week: the board always has work in progress
        var lastWeek = open[^6..];
        var serviceDays = Enumerable.Range(0, 40).Select(i => i < 35 ? Pick(open) : Pick(lastWeek)).ToList();
        // 200 sales: busier on Saturdays and as the store gets known
        var weights = open.Select(d => (Day(d).DayOfWeek == DayOfWeek.Saturday ? 1.6 : 1.0)
            * (0.7 + 0.6 * (d + Days) / Days) * (0.6 + 0.8 * random.NextDouble())).ToList();
        var sum = weights.Sum();
        var sales = new int[open.Count];
        var fractions = new List<(double Value, int Index)>();
        for (var i = 0; i < weights.Count; i++)
        {
            var share = 200 * weights[i] / sum;
            sales[i] = (int)share;
            fractions.Add((share % 1, i));
        }
        foreach (var (_, index) in fractions.OrderByDescending(f => f.Value).Take(200 - sales.Sum()))
        {
            sales[index]++;
        }
        for (var i = 0; i < open.Count; i++)
        {
            var d = open[i];
            if (purchaseDays.Contains(d))
            {
                var when = Moment(d, 8, Between(0, 50));
                var since = Mark();
                await Purchase();
                await Moved(since, when, PurchaseTables);
            }
            if (sales[i] > 0)
            {
                await SalesDay(d, sales[i]);
            }
            foreach (var _ in serviceDays.Where(sd => sd == d))
            {
                int hour = Between(9, 18), minute = Between(0, 60);
                var when = Moment(d, hour, minute);
                var since = Mark();
                await ServiceOrder(d);
                await Moved(since, when, ServiceTables);
            }
        }
    }

    private async Task SalesDay(int d, int count)
    {
        // The seller at the head office, the manager at the branch, each with a cash session
        Operator[] operators = [new("seller", matriz, warehouseMatriz), new("manager", filial, warehouseFilial)];
        var sessions = new Dictionary<string, string>();
        foreach (var o in operators)
        {
            var when = Moment(d, 8, 30);
            var since = Mark();
            var session = await Send(HttpMethod.Post, "/v1/cash-sessions/open",
                new JsonObject { ["storeId"] = o.Store, ["financialAccountId"] = cashAccount, ["openingAmount"] = "150.00" }, o.User, 201);
            sessions[o.Store] = Str(session, "id");
            await Moved(since, when, CashTables);
        }
        var minutes = Enumerable.Range(0, count).Select(_ => Between(9 * 60, 19 * 60)).Order().ToList();
        foreach (var minute in minutes)
        {
            var o = Between(0, 3) < 2 ? operators[0] : operators[1];
            var when = Moment(d, minute / 60, minute % 60);
            var since = Mark();
            await Sale(o.User, o.Store, o.Warehouse);
            await Moved(since, when, SaleTables);
        }
        foreach (var o in operators)
        {
            var when = Moment(d, 19, 10);
            var since = Mark();
            var session = sessions[o.Store];
            var expected = Str(await Send(HttpMethod.Get, $"/v1/cash-sessions/{session}/summary", null, o.User, 200), "expected");
            await Send(HttpMethod.Post, $"/v1/cash-sessions/{session}/close", new JsonObject { ["closingAmountDeclared"] = expected }, o.User, 200);
            await Moved(since, when, CashTables);
        }
        Count("cashSessions", 2);
    }

    private async Task Sale(string seller, string store, string warehouse)
    {
        var available = products.Where(p => Available(warehouse, p.Id) >= 1).ToList();
        var howMany = Between(1, 4);
        var items = new JsonArray();
        var sold = new List<(string Product, decimal Quantity)>();
        foreach (var p in Distinct(available, howMany))
        {
            var quantity = p.Cost > 300 ? 1 : Math.Min(Between(1, 4), (int)Available(warehouse, p.Id));
            var line = new JsonObject { ["productId"] = p.Id, ["quantity"] = Text(quantity) };
            if (Between(0, 8) == 0)
            {
                line["discountPercent"] = "5";
            }
            items.Add((JsonNode)line);
            sold.Add((p.Id, quantity));
        }
        if (items.Count == 0)
        {
            return;
        }
        var customer = Between(0, 10) < 4 ? Pick(customers) : null;
        var channel = Between(0, 10) >= 7 ? Pick(["phone", "online", "mobile"]) : "counter";
        var body = new JsonObject { ["storeId"] = store, ["customerId"] = customer, ["channel"] = channel, ["items"] = items };
        // A few quotes that were never closed (older ones expire), the rest sold at once
        if (Between(0, 14) == 0)
        {
            var quote = await Send(HttpMethod.Post, "/v1/sales-orders", body, seller, 201);
            await Send(HttpMethod.Post, $"/v1/sales-orders/{Str(quote, "id")}/quote", null, seller, 200);
            Count("salesOrders", 1);
            Count("quotes", 1);
            return;
        }
        var total = decimal.Parse(Str(await Send(HttpMethod.Post, "/v1/sales-orders/calculate", body, seller, 200), "total"), CultureInfo.InvariantCulture);
        var roll = Between(0, 100);
        JsonObject Payment(string kind, int? installments = null)
        {
            var payment = new JsonObject { ["paymentMethodId"] = methods.GetValueOrDefault(kind), ["amount"] = DemoValues.Money(total) };
            if (installments is { } n)
            {
                payment["installments"] = n;
            }
            return payment;
        }
        JsonObject chosen;
        if (roll < 30)
        {
            chosen = Payment("cash");
            chosen["receivedAmount"] = DemoValues.Money(Math.Ceiling(total / 10) * 10);
        }
        else if (roll < 60)
        {
            chosen = Payment("pix");
        }
        else if (roll < 75)
        {
            chosen = Payment("debit_card");
        }
        else if (roll < 93)
        {
            chosen = Payment("credit_card", total > 300 ? Between(1, 7) : 1);
        }
        else if (customer is null)
        {
            chosen = Payment("credit_card", 1);
        }
        else
        {
            chosen = Payment("store_credit", Between(2, 5));
        }
        body["complete"] = true;
        body["payments"] = new JsonArray(chosen);
        var sale = await Send(HttpMethod.Post, "/v1/sales-orders", body, seller, 201);
        Count("salesOrders", 1);
        foreach (var (product, quantity) in sold)
        {
            stock[(warehouse, product)] = Available(warehouse, product) - quantity;
        }
        // Now and then a return on the same day (not of store credit, whose title would be paid later)
        if (Between(0, 40) == 0 && roll < 93)
        {
            await Send(HttpMethod.Post, $"/v1/sales-orders/{Str(sale, "id")}/cancel", new JsonObject { ["reason"] = "Devolução do cliente" }, "manager", 200);
            foreach (var (product, quantity) in sold)
            {
                stock[(warehouse, product)] = Available(warehouse, product) + quantity;
            }
            Count("cancelledSales", 1);
        }
    }

    private async Task Purchase()
    {
        // What is lowest at the head office, from one supplier
        var warehouse = warehouseMatriz;
        var low = products.OrderBy(p => Available(warehouse, p.Id) / (p.Cost > 500 ? 1 : 5)).ToList();
        var take = Between(6, 12);
        var items = new JsonArray();
        var lines = new List<(string Product, int Quantity)>();
        foreach (var p in low.Take(take))
        {
            var quantity = p.Cost > 500 ? Between(3, 6) : Between(15, 40);
            var unitCost = DemoValues.Round(p.Cost * Factor(0.95, 0.1));
            items.Add((JsonNode)new JsonObject { ["productId"] = p.Id, ["quantity"] = Text(quantity), ["unitCost"] = DemoValues.Money(unitCost) });
            lines.Add((p.Id, quantity));
        }
        var supplier = Pick(suppliers);
        var freight = Between(0, 4) * 25m;
        var order = await PostText("/v1/purchase-orders", new JsonObject
        {
            ["supplierId"] = supplier, ["storeId"] = matriz, ["freightAmount"] = DemoValues.Money(freight), ["items"] = items,
        });
        await Send(HttpMethod.Post, $"/v1/purchase-orders/{order}/send", null, "owner", 200);
        var receipt = await Send(HttpMethod.Post, $"/v1/purchase-orders/{order}/receive", null, "owner", 201);
        await Send(HttpMethod.Post, $"/v1/purchase-receipts/{Str(receipt, "id")}/confirm",
            new JsonObject { ["invoiceNumber"] = Text(Between(1000, 99999)), ["invoiceDate"] = DateText(today) }, "owner", 200);
        foreach (var (product, quantity) in lines)
        {
            stock[(warehouse, product)] = Available(warehouse, product) + quantity;
        }
        Count("purchaseOrders", 1);
    }

    private async Task ServiceOrder(int d)
    {
        var (kind, model, issue, partCategory) = Pick(DemoCatalog.Equipments);
        var candidates = products.Where(p => p.Category == partCategory && Available(warehouseMatriz, p.Id) >= 1).ToList();
        var part = Distinct(candidates, 1).FirstOrDefault();
        var labor = services[Between(0, 15)];
        var items = new JsonArray(new JsonObject { ["productId"] = labor.Id, ["quantity"] = "1" });
        var withPart = false;
        if (part is not null && Between(0, 4) > 0)
        {
            items.Add((JsonNode)new JsonObject { ["productId"] = part.Id, ["quantity"] = "1" });
            withPart = true;
        }
        var order = await Post("/v1/service-orders", new JsonObject
        {
            ["customerId"] = Pick(customers), ["storeId"] = matriz, ["technicianId"] = users["technician"].UserId,
            ["priority"] = Pick(["normal", "normal", "normal", "high", "low", "urgent"]), ["reportedIssue"] = issue,
            ["equipments"] = new JsonArray(new JsonObject
            {
                ["equipmentType"] = kind, ["model"] = model, ["serialNumber"] = "SN" + RandomText(8, "0123456789ABCDEF"),
            }),
            ["items"] = items,
        });
        var path = "/v1/service-orders/" + Str(order, "id");
        // How far it went depends on its age: the old ones were delivered
        var age = -d;
        var target = age > 20
            ? Between(0, 10) switch { 0 => "cancelled", 1 => "completed", _ => "delivered" }
            : age > 7
                ? Pick(["delivered", "delivered", "completed", "in_progress", "awaiting_parts"])
                : Pick(["open", "diagnosing", "awaiting_approval", "approved", "in_progress", "completed"]);
        Task<JsonNode> Status(string to) => PostOk(path + "/status", new JsonObject { ["status"] = to });
        await Advance();
        Count("serviceOrders", 1);
        Count("serviceOrders." + target, 1);

        async Task Advance()
        {
            if (target == "cancelled")
            {
                await PostOk(path + "/cancel", new JsonObject { ["reason"] = "Cliente desistiu do reparo" });
                return;
            }
            if (target == "open")
            {
                return;
            }
            await Status("diagnosing");
            if (target == "diagnosing")
            {
                return;
            }
            await Status("awaiting_approval");
            if (target == "awaiting_approval")
            {
                return;
            }
            await PostOk(path + "/approval", new JsonObject
            {
                ["approved"] = true, ["approvedByName"] = Str(order, "contactName"), ["channel"] = Pick(["whatsapp", "telefone", "presencial"]),
            });
            if (target == "approved")
            {
                return;
            }
            await Status("in_progress");
            if (target == "awaiting_parts")
            {
                await Status("awaiting_parts");
                return;
            }
            if (target is not ("completed" or "delivered"))
            {
                return;
            }
            var finished = await PostOk(path + "/complete", new JsonObject
            {
                ["diagnosis"] = "Defeito confirmado na avaliação", ["solution"] = "Reparo realizado e testado", ["warrantyDays"] = 90,
            });
            if (part is not null && withPart)
            {
                stock[(warehouseMatriz, part.Id)] = Available(warehouseMatriz, part.Id) - 1;
            }
            if (target == "delivered")
            {
                var method = methods.GetValueOrDefault(Pick(["pix", "pix", "debit_card", "credit_card"]));
                await PostOk(path + "/deliver", new JsonObject
                {
                    ["payments"] = new JsonArray(new JsonObject { ["paymentMethodId"] = method, ["amount"] = Str(finished, "total") }),
                });
            }
        }
    }

    /// <summary>The monthly bills, paid on their due dates except the last energy bill</summary>
    private async Task PayBills()
    {
        var categories = new Dictionary<string, string>();
        var thisMonth = new DateOnly(today.Year, today.Month, 1);
        for (var back = 3; back >= 0; back--)
        {
            var first = thisMonth.AddMonths(-back);
            foreach (var (code, description, amount, dueDay) in DemoCatalog.Bills)
            {
                if (!categories.TryGetValue(code, out var category))
                {
                    categories[code] = category = await FinancialCategory(code);
                }
                var value = amount > 0
                    ? amount
                    : DemoValues.Round(code == "2.06" ? 650 + Between(0, 300) : 1400 + Between(0, 900));
                var due = first.AddDays(dueDay - 1);
                var title = await Post("/v1/financial-titles", new JsonObject
                {
                    ["kind"] = "payable", ["description"] = $"{description} {first.ToString("MM/yyyy", CultureInfo.InvariantCulture)}",
                    ["categoryId"] = category, ["issueDate"] = DateText(first), ["competenceDate"] = DateText(first),
                    ["totalAmount"] = DemoValues.Money(value),
                    ["installments"] = new JsonArray(new JsonObject { ["dueDate"] = DateText(due), ["amount"] = DemoValues.Money(value) }),
                });
                var lastEnergy = code == "2.06" && due < today && due >= today.AddDays(-30);
                if (due < today && !lastEnergy)
                {
                    await PostOk($"/v1/financial-installments/{Str(title, "installments[0].id")}/settle",
                        new JsonObject { ["accountId"] = bankAccount, ["paidAt"] = DateText(due) });
                }
                Count("bills", 1);
            }
        }
    }

    /// <summary>What fell due: card receivables arrive, most store credit and supplier bills are paid</summary>
    private async Task Settle()
    {
        var overdue = List(await Get("/v1/financial-installments?overdue=true&size=500")).ToList();
        var storeCredit = methods.GetValueOrDefault("store_credit");
        var cards = new[] { "credit_card", "debit_card" }.Select(methods.GetValueOrDefault).OfType<string>().ToList();
        foreach (var each in overdue)
        {
            var source = Str(each, "sourceType");
            var method = each["paymentMethodId"] is JsonValue m && m.TryGetValue<string>(out var id) ? id : null;
            var pay = source switch
            {
                "purchase_receipt" => Between(0, 10) < 9,
                "sales_order" or "service_order" when method is not null && storeCredit is not null && method == storeCredit => Between(0, 10) < 7,
                "sales_order" or "service_order" => true,
                _ => false,
            };
            var account = method is not null && cards.Contains(method) && cardAccount.Length > 0 ? cardAccount : bankAccount;
            if (pay)
            {
                await PostOk($"/v1/financial-installments/{Str(each, "id")}/settle",
                    new JsonObject { ["accountId"] = account, ["paidAt"] = Str(each, "dueDate") });
                Count("settledInstallments", 1);
            }
        }
    }
}
