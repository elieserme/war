using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Prepares an open register and returns its store, account, cash method and session.</summary>
    private static async Task<(Guid Store, Guid Account, Guid Method, Guid Session)> Register(HttpClient c, DateOnly? openingDate = null)
    {
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var financialAccountId = await Create(c, "financial-accounts", new { storeId, name = "Caixa", kind = "cash", openingBalance = 50, openingDate });
        var method = await Create(c, "payment-methods", new { name = "Dinheiro", kind = "cash", allowsChange = true, financialAccountId });
        var session = await Create(c, "cash-sessions/open", new { storeId, financialAccountId, openingAmount = 50 });
        return (storeId, financialAccountId, method, session);
    }

    /// <summary>Checks private immutable report versions after an interrupted save.</summary>
    [Fact]
    public async Task SalesVersionsArePrivateAndAppendOnlyAcrossLostResponses()
    {
        using var owner = await Shop("870012340029");
        var storeId = (await Call(owner, "me")).GetProperty("stores")[0].GetGuid();
        const string route = "../reports/sales-item-totals/versions";
        var input = new {
            reportId = Ids.New(), operationId = Ids.New(), expectedRevision = 0,
            name = "Monthly sales", columns = new[] { "netSales", "saleCount" }, groupBy = "month",
            dateFrom = "2024-01-01", dateTo = "2024-02-29", storeId
        };
        var writes = await Task.WhenAll(Call(owner, route, input), Call(owner, route, input));
        Assert.Equal(writes[0].GetRawText(), writes[1].GetRawText());
        await Call(owner, route, input with { name = "Changed" }, 409);
        await Call(owner, route, input with { operationId = Ids.New() }, 409);
        var next = input with { operationId = Ids.New(), expectedRevision = 1, columns = new[] { "grossMargin" } };
        Assert.Equal(2, (await Call(owner, route, next)).GetProperty("revision").GetInt32());
        Assert.Equal(1, (await Call(owner, route, input)).GetProperty("revision").GetInt32());
        var rows = (await Call(owner, route)).GetProperty("items");
        Assert.Equal(2, rows.GetArrayLength());
        Assert.Equal("grossMargin", rows[0].GetProperty("columns")[0].GetString());
        await Call(owner, route, input with { storeId = Ids.New() }, 422);
        await Call(owner, route, input with { columns = new[] { "unknown" } }, 422);
        var role = (await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller");
        var email = Email("private-reports");
        await Create(owner, "users/invitations", new { email, roleIds = new[] { Id(role) }, storeIds = new[] { storeId } });
        using var reader = Client();
        Use(reader, await Call(reader, "invitations/" + await Link(email, "invite") + "/accept", new { name = "Reader", password = Password }));
        Assert.Empty((await Call(reader, route)).GetProperty("items").EnumerateArray());
        await Call(reader, route, next, 403);
        await Call(reader, route, input);
        Assert.Single((await Call(reader, route)).GetProperty("items").EnumerateArray());
        // Exercise PostgreSQL policies without EF's actor filter.
        await using var connection = await db.Source.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = connection.CreateCommand();
        command.Parameters.AddWithValue("owner", Id((await Call(owner, "me")).GetProperty("user")));
        command.Parameters.AddWithValue("reader", Id((await Call(reader, "me")).GetProperty("user")));
        command.Parameters.AddWithValue("report", input.reportId);
        command.CommandText = "SELECT set_config('app.actor_id', @owner::text, true)";
        await command.ExecuteNonQueryAsync();
        command.CommandText = """
            SELECT set_config('app.tenant_id', tenant_id::text, true), set_config('app.company_id', company_id::text, true)
            FROM identity.company_user WHERE user_id = @owner
            """;
        await command.ExecuteNonQueryAsync();
        const string count = "SELECT count(*) FROM reporting.report_version WHERE report_id = @report";
        command.CommandText = count;
        Assert.Equal(2L, await command.ExecuteScalarAsync());
        command.CommandText = "SELECT set_config('app.actor_id', @reader::text, true)";
        await command.ExecuteNonQueryAsync();
        command.CommandText = count;
        Assert.Equal(1L, await command.ExecuteScalarAsync());
        command.CommandText = "SELECT set_config('app.company_id', '', true)";
        await command.ExecuteNonQueryAsync();
        command.CommandText = count;
        Assert.Equal(0L, await command.ExecuteScalarAsync());
    }

    /// <summary>Checks payment separation and revenue-weighted margins across sales.</summary>
    [Fact]
    public async Task SaleReportKeepsPaymentsSeparateAndWeightsMarginByRevenue()
    {
        using var c = await Shop("870012340011");
        var openingDate = new DateOnly(2024, 1, 1);
        var (storeId, _, method, _) = await Register(c, openingDate);
        const string source = "../reports/sales-item-totals?dateFrom=2024-01-01&dateTo=2024-02-29";
        const string path = source + "&profit=true";
        var empty = await Call(c,path);
        Assert.Equal(JsonValueKind.Null,empty.GetProperty("grossMargin").ValueKind);
        var noSales = await Call(c, path + "&groupBy=month");
        Assert.Empty(noSales.GetProperty("groups").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, noSales.GetProperty("totals").GetProperty("grossMargin").ValueKind);
        var account = await Create(c, "financial-accounts", new { storeId, openingDate, kind = "checking", name = "Banco" });
        var pix = await Create(c,"payment-methods",new { name = "Pix",kind = "pix",financialAccountId = account });
        var (w,productId) = await StockItem(c);
        await Adjust(c,w,productId,5,12);
        await Create(c,"sales-orders",new { storeId, issueDate = "2024-01-31", complete = true,
            items = Enumerable.Range(0,5).Select(_ => new { productId,quantity = 1,unitPrice = 20 }).ToArray(),
            payments = new[] { new { paymentMethodId = method,amount = 60 },new { paymentMethodId = pix,amount = 40 } } });
        Assert.Equal("100.00",Value(await Call(c,path),"netSales"));
        Assert.Contains("1,100.00,100.00,40.00,40.0000",await c.GetStringAsync(path+"&format=csv"));
        using (var firstPdf = UglyToad.PdfPig.PdfDocument.Open(await c.GetByteArrayAsync(path+"&format=pdf")))
            Assert.Contains("100.00",firstPdf.GetPage(1).Text);
        using (var firstStream = new MemoryStream(await c.GetByteArrayAsync(path+"&format=xlsx")))
        using (var firstBook = new ClosedXML.Excel.XLWorkbook(firstStream))
            Assert.Equal(100,firstBook.Worksheet(1).Cell("B3").GetDouble());
        var next = await Create(c,"products",new { sku = "REPORT2",name = "Second",unitId = await UnitId(c),salePrice = 300 });
        await Adjust(c,w,next,1,270);
        await Create(c,"sales-orders",new { storeId,issueDate = "2024-02-01",complete = true,items = new[] { new { productId = next,quantity = 1 } },
            payments = new[] { new { paymentMethodId = method,amount = 300 } } });
        const string ranking = "../reports/product-ranking?dateFrom=2024-01-01&dateTo=2024-02-29&size=1";
        Assert.Equal(productId, (await Call(c, ranking))[0].GetProperty("productId").GetGuid());
        Assert.Equal(next, (await Call(c, ranking + "&page=1"))[0].GetProperty("productId").GetGuid());
        using var emptyPage = await c.GetAsync(ranking + "&page=2");
        emptyPage.EnsureSuccessStatusCode();
        Assert.Equal("2", Assert.Single(emptyPage.Headers.GetValues("X-Total-Count")));
        Assert.Empty((await emptyPage.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray());
        Assert.Empty((await Call(c, ranking + "&storeId=" + Ids.New())).EnumerateArray());
        var totals = await Call(c,path);
        Assert.Equal(2,totals.GetProperty("saleCount").GetInt32());
        Assert.Equal("400.00",Value(totals,"netSales"));
        Assert.Equal("70.00",Value(totals,"grossProfit"));
        Assert.Equal("17.5000",Value(totals,"grossMargin"));
        Assert.Contains("2,400.00,200.00,70.00,17.5000",await c.GetStringAsync(path+"&format=csv"));
        using var pdf = UglyToad.PdfPig.PdfDocument.Open(await c.GetByteArrayAsync(path+"&format=pdf"));
        Assert.Contains("400.00",pdf.GetPage(1).Text);
        Assert.Contains("17.5000",pdf.GetPage(1).Text);
        using var stream = new MemoryStream(await c.GetByteArrayAsync(path+"&format=xlsx"));
        using var book = new ClosedXML.Excel.XLWorkbook(stream);
        Assert.Equal(400,book.Worksheet(1).Cell("B3").GetDouble());
        Assert.Equal(17.5,book.Worksheet(1).Cell("B6").GetDouble());
        const string selected = source + "&columns=grossMargin,saleCount";
        const string monthly = source + "&groupBy=month&columns=netSales,grossMargin,averageTicket";
        var summary = await Call(c, monthly);
        var months = summary.GetProperty("groups");
        Assert.Equal(2, months.GetArrayLength());
        Assert.Equal("2024-01", Value(months[0], "period"));
        Assert.Equal("40.0000", Value(months[0].GetProperty("values"), "grossMargin"));
        Assert.Equal("10.0000", Value(months[1].GetProperty("values"), "grossMargin"));
        Assert.Equal("17.5000", Value(summary.GetProperty("totals"), "grossMargin"));
        Assert.Equal("200.00", Value(summary.GetProperty("totals"), "averageTicket"));
        Assert.Equal("2024-01-31", Value((await Call(c, source + "&groupBy=day")).GetProperty("groups")[0], "period"));
        Assert.Equal("period,netSales,grossMargin,averageTicket\r\n2024-01,100.00,40.0000,100.00\r\n2024-02,300.00,10.0000,300.00\r\nTotal,400.00,17.5000,200.00\r\n",
            await c.GetStringAsync(monthly + "&format=csv"));
        using var groupedPdf = UglyToad.PdfPig.PdfDocument.Open(await c.GetByteArrayAsync(monthly + "&format=pdf"));
        Assert.Contains("2024-01", groupedPdf.GetPage(1).Text);
        Assert.Contains("17.5000", groupedPdf.GetPage(1).Text);
        using var groupedData = new MemoryStream(await c.GetByteArrayAsync(monthly + "&format=xlsx"));
        using var groupedBook = new ClosedXML.Excel.XLWorkbook(groupedData);
        Assert.Equal(100, groupedBook.Worksheet(1).Cell("B2").GetDouble());
        Assert.Equal(17.5, groupedBook.Worksheet(1).Cell("C4").GetDouble());
        await Call(c, source + "&groupBy=unknown", status:422);
        await Call(c, source + "&groupBy=month&groupBy=day", status:422);
        var projection = await Call(c, selected);
        Assert.Equal(2, projection.EnumerateObject().Count());
        Assert.Equal(2, projection.GetProperty("saleCount").GetInt32());
        Assert.Equal("17.5000", Value(projection, "grossMargin"));
        Assert.Equal("grossMargin,saleCount\r\n17.5000,2\r\n", await c.GetStringAsync(selected + "&format=csv"));
        using var subset = UglyToad.PdfPig.PdfDocument.Open(await c.GetByteArrayAsync(selected + "&format=pdf"));
        Assert.Contains("17.5000", subset.GetPage(1).Text);
        Assert.DoesNotContain("400.00", subset.GetPage(1).Text);
        using var data = new MemoryStream(await c.GetByteArrayAsync(selected + "&format=xlsx"));
        using var workbook = new ClosedXML.Excel.XLWorkbook(data);
        Assert.Equal("0.0000", workbook.Worksheet(1).Cell("B2").Style.NumberFormat.Format);
        Assert.Equal(2, workbook.Worksheet(1).Cell("B3").GetDouble());
        foreach (var invalid in new[] { "", "unknown", "netSales,netSales", "netSales&columns=grossMargin" })
            await Call(c, "../reports/sales-item-totals?columns=" + invalid, status:422);
        Assert.Equal(5, (await Call(c, "../reports"))[0].GetProperty("columns").GetArrayLength());
        var role = (await Call(c,"../roles")).EnumerateArray().Single(r => Value(r,"code") == "seller");
        var email = Email("report-seller");
        await Create(c,"users/invitations",new { email,roleIds = new[] { Id(role) },storeIds = new[] { storeId } });
        using var seller = Client();
        Use(seller,await Call(seller,"invitations/"+await Link(email,"invite")+"/accept",new { name = "Seller",password = Password }));
        var ownerId = Id((await Call(c, "me")).GetProperty("user"));
        Assert.Empty((await Call(seller, ranking + "&sellerId=" + ownerId)).EnumerateArray());
        Assert.Equal(0, (await Call(seller, source)).GetProperty("saleCount").GetInt32());
        await Call(seller,path,status:403);
        await Call(seller, selected + "&profit=false", status:403);
        await Call(seller, monthly + "&format=xlsx", status:403);
        Assert.Equal(3, (await Call(seller, "../reports"))[0].GetProperty("columns").GetArrayLength());
        foreach (var format in new[] { "pdf", "xlsx", "csv" })
            await Call(seller,path+"&format="+format,status:403);
        Assert.DoesNotContain("grossProfit",await seller.GetStringAsync("../reports/sales-item-totals?format=csv"));
    }

    /// <summary>Keeps the sold package and stable product identity in rankings.</summary>
    [Fact]
    public async Task SaleRankingUsesStableIdAndPreservesSoldPackage()
    {
        using var c = await Shop("870012340007");
        var (storeId, _, method, _) = await Register(c);
        var (w, productId) = await StockItem(c);
        await Adjust(c, w, productId, 30, 4);
        var variantId = Id((await Call(c, "../variants?productId=" + productId))[0]);
        var unitId = await UnitId(c, "CX");
        // Posts a sale for the ranking fixture.
        async Task<Guid> Sell(int factor)
        {
            var packageId = await Create(c, "packages", new { variantId, unitId, factor });
            var amount = factor * 20;
            return await Create(c, "sales-orders", new { storeId, complete = true,
                items = new[] { new { productId, packageId, quantity = 1, unitPrice = amount } },
                payments = new[] { new { paymentMethodId = method, amount, receivedAmount = amount } } });
        }
        var first = await Sell(12);
        (await c.PutAsJsonAsync("../products/" + productId, new { name = "Updated", sku = "ST-none",
            unitId = await UnitId(c), salePrice = 20 })).EnsureSuccessStatusCode();
        unitId = await UnitId(c, "PC");
        await Sell(6);
        var original = FirstLine((await Call(c, $"../sales-orders/{first}/print")).GetProperty("order"));
        Assert.Equal("Teste", Value(original, "description"));
        Assert.Equal("12.0000", Value(original, "factor"));
        const string report = "../reports/product-ranking";
        var product = Assert.Single((await Call(c, report)).EnumerateArray());
        Assert.Equal(productId, product.GetProperty("productId").GetGuid());
        Assert.Equal("Updated", Value(product, "name"));
        Assert.Equal("18.0000", Value(product, "baseQuantity"));
        Assert.Equal("360.00", Value(product, "total"));
        await Call(c, $"../sales-orders/{first}/cancel", new { reason = "Test" });
        Assert.Equal("6.0000", Value((await Call(c, report))[0], "baseQuantity"));
        using var other = await Shop("870012340008");
        Assert.Empty((await Call(other, report)).EnumerateArray());
    }

    /// <summary>Reconciles historical package conversions and repeated partial returns.</summary>
    [Fact]
    public async Task SaleRankingReconcilesPartialReturnsAcrossPackageChangesAndRetries()
    {
        using var c = await Shop("870012340099");
        var (storeId, cash, method, _) = await Register(c);
        var (warehouse, productId) = await StockItem(c);
        await Adjust(c, warehouse, productId, 650, 4);
        var variantId = Id((await Call(c, "../variants?productId=" + productId))[0]);
        var original = await Create(c, "packages", new { variantId, unitId = await UnitId(c, "CX"), factor = 12 });
        var first = await Call(c, "../sales-orders", new {
            storeId, complete = true, generalDiscountAmount = 0.01m,
            items = new[] { new { productId, packageId = original, quantity = 3, unitPrice = 240 } },
            payments = new[] { new { paymentMethodId = method, amount = 719.99m, receivedAmount = 719.99m } }
        }, 201);
        var item = Id(FirstLine(first));
        (await c.PutAsJsonAsync("../products/" + productId, new {
            name = "Updated", sku = "ST-none", unitId = await UnitId(c), salePrice = 20
        })).EnsureSuccessStatusCode();
        var packageId = await Create(c, "packages", new { variantId, unitId = await UnitId(c, "PC"), factor = 6 });
        await Create(c, "sales-orders", new {
            storeId, complete = true,
            items = Enumerable.Range(0, 100).Select(_ => new { productId, packageId, quantity = 1, unitPrice = 120 }).ToArray(),
            payments = new[] { new { paymentMethodId = method, amount = 12000, receivedAmount = 12000 } }
        });

        // Compares the reported sales measures against expected inventory and financial totals.
        async Task Check(string units, string net, string profit, string stock, string expectedCash, int sales)
        {
            var rank = Assert.Single((await Call(c, "../reports/product-ranking")).EnumerateArray());
            Assert.Equal(productId, rank.GetProperty("productId").GetGuid());
            Assert.Equal("Updated", Value(rank, "name"));
            Assert.Equal(units, Value(rank, "baseQuantity"));
            Assert.Equal(net, Value(rank, "total"));
            var totals = await Call(c, "../reports/sales-item-totals?profit=true");
            Assert.Equal(net, Value(totals, "netSales"));
            Assert.Equal(profit, Value(totals, "grossProfit"));
            Assert.Equal(sales, totals.GetProperty("saleCount").GetInt32());
            Assert.Equal(stock, Value(await Balance(c, warehouse, productId), "quantity"));
            Assert.Equal(expectedCash, await Current(c, cash));
        }

        var path = $"../sales-orders/{Id(first)}/returns";
        // Returns one portion of the original sale.
        async Task ReturnOne(string expected)
        {
            var input = new { id = Ids.New(), reason = "Return", items = new[] { new { saleItemId = item, quantity = 1 } } };
            Assert.Equal(expected, Value(await Call(c, path, input, 201), "amount"));
            Assert.Equal(input.id, Id(await Call(c, path, input)));
        }

        await Check("636.0000", "12719.99", "10175.99", "14.0000", "12769.99", 2);
        await ReturnOne("240.00");
        await Check("624.0000", "12479.99", "9983.99", "26.0000", "12529.99", 2);
        await ReturnOne("239.99");
        await Check("612.0000", "12240.00", "9792.00", "38.0000", "12290.00", 2);
        await ReturnOne("240.00");
        await Check("600.0000", "12000.00", "9600.00", "50.0000", "12050.00", 1);
        Assert.Equal(3, (await Call(c, path)).GetArrayLength());
    }

    /// <summary>Races two registers for the last unit and checks offline replay.</summary>
    [Fact]
    public async Task SaleLastUnitAcrossRegistersAndOfflineRetry()
    {
        using var c = await Shop("870012340009");
        var (storeId, _, method, _) = await Register(c);
        var (w, productId) = await StockItem(c);
        await Adjust(c, w, productId, 1, 4);
        var role = (await Call(c, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "admin");
        var email = Email("second-register");
        await Create(c, "users/invitations", new { email, roleIds = new[] { Id(role) }, storeIds = new[] { storeId } });
        using var second = Client();
        Use(second, await Call(second, "invitations/" + await Link(email, "invite") + "/accept",
            new { name = "Operator", password = Password }));
        var account = await Create(c, "financial-accounts", new { storeId, name = "Second", kind = "cash", openingBalance = 50 });
        await Create(second, "cash-sessions/open", new { storeId, financialAccountId = account, openingAmount = 50 });
        var sale = new { id = Ids.New(), storeId, complete = true,
            items = new[] { new { productId, quantity = 1, unitPrice = 20 } },
            payments = new[] { new { paymentMethodId = method, amount = 20 } } };
        const string path = "../sales-orders";
        var replies = await Task.WhenAll(c.PostAsJsonAsync(path, sale), second.PostAsJsonAsync(path, sale with { id = Ids.New() }));
        Assert.Equal(new[] { 201, 409 }, replies.Select(x => (int)x.StatusCode).Order());
        var offline = new { id = Ids.New(), storeId, sale.complete, sale.items, sale.payments,
            channel = "mobile", offlineAt = DateTimeOffset.UtcNow };
        Assert.Equal("insufficient_stock", Value(await Call(c, path, offline, 409), "code"));
        await Call(c, path + "/" + offline.id, status: 404);
        Assert.Single((await Call(c, "../financial-installments?sourceType=sales_order")).EnumerateArray());
        await Adjust(c, w, productId, 1, 4);
        await Call(c, path, offline, 201);
        Assert.Equal(offline.id, Id(await Call(c, path, offline)));
        Assert.Equal("0.0000", Value(await Balance(c, w, productId), "quantity"));
        Assert.Equal(2, (await Call(c, "../financial-installments?sourceType=sales_order")).GetArrayLength());
    }

    /// <summary>Excludes inactive devices from the register summary and retains the original payment identity.</summary>
    [Fact]
    public async Task RegisterSummaryShowsOnlyActivePendingDevicesAndPreservesPaymentIdentity()
    {
        using var c = await Shop("870012340091");
        using var other = await Shop("870012340092");
        var (store, _, method, session) = await Register(c);
        var path = $"../cash-sessions/{session}/summary";
        Assert.Empty((await Call(c, path)).GetProperty("pendingDevices").EnumerateArray());
        var device = "../sync/devices/" + Ids.New();
        var revoked = "../sync/devices/" + Ids.New();
        var body = new { platform = "android", pending = 2 };
        Assert.Equal(201, (int)(await other.PutAsJsonAsync(device, body)).StatusCode);
        Assert.Equal(201, (int)(await c.PutAsJsonAsync(device, body)).StatusCode);
        Assert.Equal(201, (int)(await c.PutAsJsonAsync(revoked, body)).StatusCode);
        Assert.Equal(204, (int)(await c.DeleteAsync(revoked)).StatusCode);
        var (warehouse, productId) = await StockItem(c);
        await Adjust(c, warehouse, productId, 1, 4);
        await Call(c, "../sales-orders", new { id = Ids.New(), storeId = store, complete = true,
            items = new[] { new { productId, quantity = 1, unitPrice = 20 } },
            payments = new[] { new { paymentMethodId = method, amount = 20 } } }, 201);
        var summary = await Call(c, path);
        var pending = Assert.Single(summary.GetProperty("pendingDevices").EnumerateArray());
        Assert.Equal(2, pending.GetProperty("pending").GetInt32());
        Assert.Equal(new[] { "id", "lastSeenAt", "name", "number", "pending" },
            pending.EnumerateObject().Select(p => p.Name).Order());
        var payment = Assert.Single(summary.GetProperty("methods").EnumerateArray());
        Assert.Equal(method, payment.GetProperty("paymentMethodId").GetGuid());
        Assert.Equal("20.00", Value(payment, "amount"));
        Assert.Equal("0.00", Value(summary, "refunds"));
        Assert.Equal(200, (int)(await c.PutAsJsonAsync(device, body with { pending = 0 })).StatusCode);
        Assert.Empty((await Call(c, path)).GetProperty("pendingDevices").EnumerateArray());
        Assert.Equal(200, (int)(await c.PutAsJsonAsync(device, body)).StatusCode);
        await Call(c, $"../cash-sessions/{session}/close", new { closingAmountDeclared = 70 });
        Assert.Empty((await Call(c, path)).GetProperty("pendingDevices").EnumerateArray());
    }

    /// <summary>Keeps the original shift on replay while rejecting new late postings.</summary>
    [Fact]
    public async Task SaleReplayAfterCloseKeepsOriginalRegisterAndRejectsLatePosting()
    {
        using var c = await Shop("870012340010");
        var (storeId, cash, method, session) = await Register(c);
        var (w, productId) = await StockItem(c);
        await Adjust(c, w, productId, 2, 4);
        var sale = new { id = Ids.New(), storeId, complete = true, channel = "desktop",
            provisionalCode = "D03-000124", offlineAt = DateTimeOffset.UtcNow,
            items = new[] { new { productId, quantity = 1, unitPrice = 20 } },
            payments = new[] { new { paymentMethodId = method, amount = 20 } } };
        const string path = "../sales-orders";
        await Call(c, path, sale, 201);
        await Call(c, $"../cash-sessions/{session}/close", new { closingAmountDeclared = 70 });
        var next = await Create(c, "cash-sessions/open", new { storeId, financialAccountId = cash, openingAmount = 70 });
        var replay = await Call(c, path, sale);
        Assert.Equal(session, replay.GetProperty("cashSessionId").GetGuid());
        Assert.Equal(sale.id, Id(Assert.Single((await Call(c, path + "?code=D03-000124")).EnumerateArray())));
        var late = sale with { id = Ids.New(), provisionalCode = "D03-000125" };
        Assert.Equal("cash_session_review", Value(await Call(c, path, late, 409), "code"));
        Assert.Equal("70.00", Value(await Call(c, $"../cash-sessions/{next}/summary"), "expected"));
        Assert.Equal("70.00", await Current(c, cash));
        Assert.Equal("1.0000", Value(await Balance(c, w, productId), "quantity"));
        Assert.Single((await Call(c, "../financial-installments?sourceType=sales_order")).EnumerateArray());
    }

    /// <summary>Checks mixed offline settlement, cost visibility and historical snapshots.</summary>
    [Fact]
    public async Task SaleOfflineMixedReplayCostAndHistory()
    {
        using var c = await Shop("870012340001");
        var (storeId, cash, method, session) = await Register(c);
        var (w, productId) = await StockItem(c);
        await Adjust(c, w, productId, 10, 4);
        var bank = await AccountFor(c, storeId);
        var pix = await Create(c, "payment-methods", new { name = "Pix", kind = "pix", financialAccountId = bank });
        var input = new { id = Ids.New(), channel = "mobile", offlineAt = DateTimeOffset.UtcNow, storeId, complete = true,
            items = new[] { new { productId, quantity = "3.0000", unitPrice = "20.00", commissionPercent = 5 } },
            payments = new object[] { new { paymentMethodId = method, amount = 20, receivedAmount = 50 },
                new { paymentMethodId = pix, amount = 40 } } };
        var results = await Task.WhenAll(c.PostAsJsonAsync("../sales-orders", input), c.PostAsJsonAsync("../sales-orders", input));
        Assert.Equal(new[] { 200, 201 }, results.Select(x => (int)x.StatusCode).Order());
        var path = "../sales-orders/" + input.id;
        var sale = await Call(c, path);
        Assert.Equal("PV-000001", Value(sale, "code"));
        Assert.Equal("30.00", Value(sale, "changeAmount"));
        Assert.Equal("12.00", Value(sale, "totalCost"));
        Assert.Equal("7.0000", Value(await Balance(c, w, productId), "quantity"));
        Assert.Equal("70.00", await Current(c, cash));
        Assert.Equal("40.00", await Current(c, bank));
        Assert.Equal("70.00", Value(await Call(c, $"../cash-sessions/{session}/summary"), "expected"));
        Assert.Equal("48.00", Value(await Call(c, "../reports/dre"), "result"));
        Assert.Equal("3.00", Value((await Call(c, "../reports/commissions"))[0], "released"));
        Assert.Equal(2, (await Call(c, "../financial-installments?sourceType=sales_order")).GetArrayLength());
        await Call(c, "../sales-orders", input with { channel = "desktop" }, 409);
        (await c.PutAsJsonAsync("../products/" + productId, new { name = "Alterado", sku = "ST-none", unitId = await UnitId(c), salePrice = 30 })).EnsureSuccessStatusCode();
        var receipt = await Call(c, path + "/print");
        Assert.Equal("sessenta reais", Value(receipt, "totalInWords"));
        Assert.Equal("Teste", Value(FirstLine(receipt.GetProperty("order")), "description"));
        var feed = (await Call(c, "../sync/changes?profile=mobile")).GetProperty("changes").EnumerateArray();
        Assert.Single(feed, x => Value(x, "entity") == "sales_order" && Id(x) == input.id);
        Assert.Single(feed, x => Value(x, "entity") == "cash_session" && Id(x) == session);
        using var other = await Shop("870012340002");
        await Call(other, path, status: 404);
        await Call(other, "../cash-sessions/" + session, status: 404);
        await Call(c, path + "/cancel", new { reason = "Erro" });
        Assert.Equal("50.00", await Current(c, cash));
        Assert.Equal("0.00", await Current(c, bank));
        Assert.Equal("10.0000", Value(await Balance(c, w, productId), "quantity"));
        Assert.Equal("0.00", Value(await Call(c, "../reports/dre"), "result"));
    }

    /// <summary>Checks stock release and rollback when a sale leaves the quoted or held state.</summary>
    [Fact]
    public async Task SaleQuoteHoldEditReleaseAndFailedCheckout()
    {
        using var c = await Shop("870012340003");
        var (storeId, cash, method, _) = await Register(c);
        var (w, productId) = await StockItem(c);
        await Adjust(c, w, productId, 10, 5);
        // Builds sale input with a controlled quantity.
        object Draft(int quantity) => new { storeId, items = new[] { new { productId, quantity } } };
        Assert.Equal("80.00", Value(await Call(c, "../sales-orders/calculate", Draft(4)), "total"));
        var id = await Create(c, "sales-orders", Draft(4));
        var path = "../sales-orders/" + id;
        await Call(c, path + "/quote", new {});
        await Call(c, path + "/confirm", new {});
        Assert.Equal("6.0000", Value(await Balance(c, w, productId), "available"));
        Assert.Equal(409, (int)(await c.PutAsJsonAsync(path, Draft(11))).StatusCode);
        Assert.Equal("6.0000", Value(await Balance(c, w, productId), "available"));
        (await c.PutAsJsonAsync(path, Draft(7))).EnsureSuccessStatusCode();
        Assert.Equal("3.0000", Value(await Balance(c, w, productId), "available"));
        await Call(c, path + "/cancel", new { reason = "Desistência" });
        Assert.Equal("10.0000", Value(await Balance(c, w, productId), "available"));
        await Call(c, "../sales-orders", new { storeId, complete = true, items = new[] { new { productId, quantity = 11 } },
            payments = new[] { new { paymentMethodId = method, amount = 220 } } }, 409);
        Assert.Equal("50.00", await Current(c, cash));
        Assert.Empty((await Call(c, "../financial-titles")).EnumerateArray());
    }

    /// <summary>Checks partial reimbursement, duplicate rejection and cash timing.</summary>
    [Fact]
    public async Task SaleReturnPartialNoDoubleRefundAndLateCash()
    {
        using var c = await Shop("870012340004");
        var (storeId, cash, method, session) = await Register(c);
        var (w, productId) = await StockItem(c);
        await Adjust(c, w, productId, 10, 4);
        var input = new { storeId, id = Ids.New(), channel = "desktop", offlineAt = DateTimeOffset.UtcNow,
            complete = true, items = new[] { new { productId, quantity = 3, commissionPercent = 10 } },
            generalDiscountAmount = 3, payments = new[] { new { paymentMethodId = method, amount = 57 } } };
        var sale = await Call(c, "../sales-orders", input, 201);
        var path = $"../sales-orders/{input.id}/returns";
        var saleItemId = Id(FirstLine(sale));
        var ret = new { id = Ids.New(), reason = "Troca", expectedAmount = "19.00", expectedReturnedAmount = "0.00",
            items = new[] { new { saleItemId, quantity = "1.0000" } } };
        Assert.Equal("return_changed", Value(await Call(c, path, ret with { expectedAmount = "20.00" }, 409), "code"));
        Assert.Empty((await Call(c, path)).EnumerateArray());
        Assert.Equal("107.00", await Current(c, cash));
        Assert.Equal("7.0000", Value(await Balance(c, w, productId), "quantity"));
        Assert.Equal("19.00", Value(await Call(c, path, ret, 201), "amount"));
        Assert.Equal(ret.id, Id(await Call(c, path, ret)));
        Assert.Equal("operation_conflict", Value(await Call(c, path, ret with { reason = "Outro" }, 409), "code"));
        Assert.Equal("return_changed", Value(await Call(c, path, ret with { id = Ids.New() }, 409), "code"));
        Assert.Single((await Call(c, path)).EnumerateArray());
        var updated = await Call(c, $"../sales-orders/{input.id}");
        Assert.Equal("19.00", Value(updated, "returnedAmount"));
        Assert.Equal("1.0000", Value(FirstLine(updated), "returnedQuantity"));
        await Call(c, path, new { id = Ids.New(), reason = "Erro", items = new[] { new { saleItemId, quantity = 3 } } }, 409);
        Assert.Equal("88.00", await Current(c, cash));
        Assert.Equal("8.0000", Value(await Balance(c, w, productId), "quantity"));
        Assert.Equal("3.80", Value((await Call(c, "../reports/commissions"))[0], "released"));
        var shift = "../cash-sessions/" + session;
        var supply = new { id = Ids.New(), amount = 10 };
        await Call(c, shift + "/supply", supply);
        await Call(c, shift + "/supply", supply);
        await Call(c, shift + "/withdrawal", supply, 409);
        await Call(c, shift + "/withdrawal", new { amount = 3 });
        var closed = await Call(c, shift + "/close", new { closingAmountDeclared = 94 });
        Assert.Equal("-1.00", Value(closed, "difference"));
        var nextShift = await Create(c, "cash-sessions/open", new { storeId, financialAccountId = cash, openingAmount = 94 });
        const string entries = "../financial-transactions?cashSessionId=";
        await Call(c, entries + "bad", status: 400);
        await Call(c, entries + Ids.New(), status: 404);
        var refund = Assert.Single((await Call(c, entries + session + "&kind=sale_return")).EnumerateArray());
        Assert.Equal(input.id, refund.GetProperty("saleId").GetGuid());
        Assert.Equal(session, refund.GetProperty("cashSessionId").GetGuid());
        Assert.Equal("debit", Value(refund, "direction"));
        Assert.Equal("19.00", Value(refund, "amount"));
        Assert.Empty((await Call(c, entries + nextShift + "&kind=sale_return")).EnumerateArray());
        Assert.Equal(ret.id, Id(await Call(c, path, ret)));
        await Call(c, "../sales-orders", input with { id = Ids.New() }, 409);
        await Call(c, "../sales-orders", input);
        Assert.Equal("95.00", await Current(c, cash));
    }

    /// <summary>Rejects changed schedules and verifies the reviewed balance against receivables.</summary>
    [Fact]
    public async Task SaleAppliesOnlyTheReviewedSchedule()
    {
        using var c = await Shop("870012340088");
        var (w, productId) = await StockItem(c);
        await Adjust(c, w, productId, 10, 4);
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var customerId = await Create(c, "partners", new { name = "Teste", personType = "individual" });
        var method = await Create(c, "payment-methods", new { name = "Prazo", kind = "store_credit",
            generatesReceivable = true, maxInstallments = 3 });
        var term = await Create(c, "payment-terms", new { name = "15/45",
            installments = new[] { new { days = 15, percent = 25 }, new { days = 45, percent = 75 } } });
        var order = await Create(c, "sales-orders", new { storeId, customerId, conditions = new { paymentTermId = term },
            items = new[] { new { productId, quantity = 5 } } });
        var path = $"../sales-orders/{order}";
        var view = await Call(c, path);
        var schedule = view.GetProperty("schedule");
        var date = DateOnly.Parse(Value(view, "issueDate"));
        Assert.Equal("25.00", Value(schedule[0], "amount"));
        Assert.Equal(date.AddDays(45), DateOnly.Parse(Value(schedule[1], "dueDate")));
        await Call(c, path + "/confirm", new {});
        var payment = new { paymentMethodId = method, amount = 100, installments = 2, schedule };
        await Call(c, path + "/complete", new { payments = new[] { payment with {
            schedule = JsonSerializer.SerializeToElement(new[] { schedule[1], schedule[0] }) } } }, 409);
        await Call(c, path + "/complete", new { payments = new[] { payment } });
        var parts = await Call(c, "../financial-installments?sourceId=" + order);
        Assert.Equal(2, parts.GetArrayLength());
        Assert.Equal("75.00", Value(parts[1], "amount"));
        Assert.Equal(date.AddDays(15), DateOnly.Parse(Value(parts[0], "dueDate")));
        var printed = (await Call(c, path + "/print")).GetProperty("order");
        Assert.True(printed.GetProperty("scheduleApplied").GetBoolean());
        Assert.Equal(schedule.GetRawText(), printed.GetProperty("schedule").GetRawText());

        var bank = await AccountFor(c, storeId);
        var pix = await Create(c, "payment-methods", new { name = "Entrada", kind = "pix", financialAccountId = bank });
        var mixed = await Create(c, "sales-orders", new { storeId, customerId, conditions = new { paymentTermId = term },
            items = new[] { new { productId, quantity = 5 } } });
        var url = $"../sales-orders/{mixed}";
        var quote = await Call(c, url);
        Assert.Equal("25.0000", quote.GetProperty("scheduleWeights")[0].GetString());
        var down = new { paymentMethodId = pix, amount = "20.02" };
        await Call(c, url + "/complete", new { payments = new object[] { down,
            new { paymentMethodId = method, amount = "79.98", installments = 2, schedule } } }, 409);
        Assert.Equal("0.00", await Current(c, bank));
        var reviewed = new[] { "20.00", "59.98" }.Select((amount, i) => new {
            paymentTermId = term, name = "15/45", dueDate = schedule[i].GetProperty("dueDate"), amount }).ToArray();
        var credit = new { paymentMethodId = method, amount = "79.98", installments = 2, schedule = reviewed };
        await Call(c, url + "/complete", new { payments = new object[] {
            new { paymentMethodId = method, amount = "20.02" }, credit } }, 422);
        await Call(c, url + "/complete", new { payments = new object[] { down, credit } });
        Assert.Equal("20.02", await Current(c, bank));
        var pending = await Call(c, "../financial-installments?status=open&sourceId=" + mixed);
        Assert.Equal(2, pending.GetArrayLength());
        Assert.Equal("20.00", Value(pending[0], "amount"));
        Assert.Equal("59.98", Value(pending[1], "amount"));
        var receipt = (await Call(c, url + "/print")).GetProperty("order");
        Assert.Equal("59.98", Value(receipt.GetProperty("schedule")[1], "amount"));

        await Adjust(c, w, productId, 10, 4);
        var offline = new { id = Ids.New(), channel = "desktop", provisionalCode = "D03-000124",
            offlineAt = new DateTimeOffset(date.ToDateTime(new TimeOnly(3, 0)), TimeSpan.Zero),
            storeId, customerId, conditions = new { paymentTermId = term },
            items = new[] { new { productId, quantity = 5 } }, complete = true,
            payments = new object[] { down, credit } };
        var first = await Call(c, "../sales-orders", offline, 201);
        Assert.Equal(offline.id, Id(first));
        Assert.Equal(offline.id, Id(await Call(c, "../sales-orders", offline)));
        Assert.Equal("40.04", await Current(c, bank));
        Assert.Equal(2, (await Call(c, "../financial-installments?status=open&sourceId=" + offline.id)).GetArrayLength());
    }

    /// <summary>Checks that commissions become available only as installments settle.</summary>
    [Fact]
    public async Task SaleInstallmentsReleaseCommissionOnlyAfterSettlement()
    {
        using var c = await Shop("870012340005");
        var (w, productId) = await StockItem(c);
        await Adjust(c, w, productId, 10, 4);
        var storeId = (await Call(c, "me")).GetProperty("stores")[0].GetGuid();
        var accountId = await AccountFor(c, storeId);
        var customerId = await Create(c, "partners", new { name = "Teste", personType = "individual" });
        var method = await Create(c, "payment-methods", new { name = "Prazo", kind = "store_credit",
            generatesReceivable = true, maxInstallments = 3 });
        var order = await Create(c, "sales-orders", new { storeId, customerId,
            items = new[] { new { productId, quantity = 5, commissionPercent = 10 } } });
        var path = $"../sales-orders/{order}";
        await Call(c, path + "/confirm", new {});
        await Call(c, path + "/complete", new { payments = new[] { new { paymentMethodId = method, amount = 100, installments = 2 } } });
        var balance = await Balance(c,w,productId);
        Assert.Equal("5.0000", Value(balance, "available"));
        Assert.Equal("5.0000", Value(balance, "quantity"));
        var parts = await Call(c, "../financial-installments?sourceId=" + order);
        Assert.Equal(2, parts.GetArrayLength());
        Assert.Equal("0.00", Value((await Call(c, "../reports/commissions"))[0], "released"));
        await Call(c, $"../financial-installments/{Id(parts[0])}/settle", new { accountId });
        Assert.Equal("5.00", Value((await Call(c, "../reports/commissions"))[0], "released"));
        await Call(c, path + "/cancel", new { reason = "Ajuste" }, 409);
        Assert.Equal("50.00", await Current(c, accountId));
        Assert.Equal("5.0000", Value(await Balance(c,w,productId), "quantity"));
    }

    /// <summary>Restricts seller visibility and prevents unauthorized price changes.</summary>
    [Fact]
    public async Task SaleSellerCannotSeeAnotherOperatorOrOverridePrice()
    {
        using var c = await Shop("870012340006");
        var (storeId, _, _, shift) = await Register(c);
        var (w, productId) = await StockItem(c);
        await Adjust(c,w,productId,5,2);
        var order = await Create(c, "sales-orders", new { storeId, items = new[] { new { productId, quantity = 1 } } });
        var role = (await Call(c,"../roles")).EnumerateArray().Single(r => Value(r,"code") == "seller");
        var email = Email("sale-seller");
        await Create(c,"users/invitations",new { email, storeIds = new[] { storeId }, roleIds = new[] { Id(role) } });
        using var seller = Client();
        Use(seller,await Call(seller,"invitations/" + await Link(email,"invite") + "/accept",
            new { name = "Teste", password = Password }));
        await Call(seller, "../sales-orders/" + order, status: 404);
        await Call(seller, "../cash-sessions/" + shift, status: 404);
        var feed = (await Call(seller, "../sync/changes")).GetProperty("changes").EnumerateArray();
        Assert.DoesNotContain(feed, x => Value(x, "entity") is "cash_session" or "sales_order");
        await Call(seller, "../sales-orders", new { storeId, items = new[] { new { productId, quantity = 1, unitPrice = 1 } } }, 403);
        await using var q = db.Source.CreateCommand("""
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
            WHERE n.nspname='sales' AND c.relkind='r' AND c.relrowsecurity AND c.relforcerowsecurity
            """);
        Assert.Equal(3L, await q.ExecuteScalarAsync());
        await using var hidden = db.Source.CreateCommand("SELECT count(*) FROM sales.sale");
        Assert.Equal(0L, await hidden.ExecuteScalarAsync());
    }
}
