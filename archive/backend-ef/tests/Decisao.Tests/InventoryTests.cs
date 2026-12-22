using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Prepares the warehouse and product used for inventory checks.</summary>
    private static async Task<(Guid Warehouse, Guid Product)> StockItem(HttpClient c, string tracking = "none")
    {
        var w = Id((await Call(c, "../warehouses?isDefault=true"))[0]);
        var p = await Create(c, "products", new { sku = "ST-" + tracking, name = "Teste", tracking,
            salePrice = 20, unitId = await UnitId(c) });
        return (w,p);
    }

    /// <summary>Posts an inventory adjustment with controlled quantity and cost.</summary>
    private static Task<JsonElement> Adjust(HttpClient c, Guid warehouseId, Guid productId, decimal quantity,
        decimal? unitCost = null, int status = 201, object[]? lots = null) => Call(c, "../stock/adjustments",
        new { warehouseId, reason = quantity > 0 ? "initial" : "loss",
            items = new[] { new { productId, quantity = Math.Abs(quantity), unitCost, lots } } }, status);

    /// <summary>Reads the persisted position for reconciliation.</summary>
    private static async Task<JsonElement> Balance(HttpClient c, Guid w, Guid p) =>
        Assert.Single((await Call(c, $"../stock/balances?warehouseId={w}&productId={p}")).EnumerateArray());

    [Fact]
    public async Task StockSerialsShareTrackedBalancesAcrossLines()
    {
        using var c = await Shop("820012360088");
        var (warehouseId, productId) = await StockItem(c, "serial");
        await Adjust(c, warehouseId, productId, 2, lots: [new { code = "A" }, new { code = "B" }]);
        var item = new { productId, quantity = 1, lots = new[] { new { code = " a " } } };
        await Call(c, "../stock/adjustments", new { warehouseId, reason = "loss", items = new[] { item, item } }, 409);
        Assert.Equal("2.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
        await Adjust(c, warehouseId, productId, -2, lots: [new { code = "a" }, new { code = "b" }]);
        Assert.Equal("0.0000", Value(await Balance(c, warehouseId, productId), "quantity"));
    }

    /// <summary>Rejects duplicate serials and stale loss decisions for stock in transit.</summary>
    [Fact]
    public async Task OpenInventorySerialTransitRejectsDuplicatesAndStaleLoss()
    {
        using var c = await Shop("820012360001");
        var origin = (await Call(c,"me")).GetProperty("stores")[0].GetGuid();
        var (fromWarehouseId,productId) = await StockItem(c,"serial");
        await Call(c, "../billing/plan/trial", new {});
        var storeId = await Create(c,"stores",new { name = "Destino" });
        var toWarehouseId = Id((await Call(c,"../warehouses?storeId="+storeId))[0]);
        var role = (await Call(c,"../roles")).EnumerateArray().Single(x => Value(x,"code") == "admin");
        var email = Email("transfer-receiver");
        await Create(c,"users/invitations",new { email,roleIds = new[] { Id(role) },storeIds = new[] { origin,storeId } });
        using var receiver = Client();
        var auth = await Call(receiver,"invitations/"+await Link(email,"invite")+"/accept",
            new { name = "Receiver",password = Password });
        Use(receiver,auth);
        var one = new { code="SR1",quantity=1 };
        var two = new { code="SR2",quantity=1 };
        await Adjust(c,fromWarehouseId,productId,2,10,lots:[one,two]);
        var count = await Create(c,"inventory-counts",new { warehouseId=fromWarehouseId,freeze=false });
        var inventory = "../inventory-counts/"+count;
        await Call(c,inventory+"/start",new {});
        using var saved = await c.PutAsJsonAsync(inventory+"/items",new { items=new[] { new { productId,countedQuantity=2 } } });
        saved.EnsureSuccessStatusCode();
        var transfer = await Create(c,"stock/transfers",new { fromWarehouseId,toWarehouseId,
            items=new[] { new { productId,quantity=2,lots=new[] { one,two } } } });
        var path = "../stock/transfers/"+transfer;
        await Call(c,path+"/dispatch",new {});
        await Adjust(c,fromWarehouseId,productId,1,10,409,[one]);
        var receipt = new { id=Ids.New(),items=new[] { new { productId,quantity=1,expectedPending=2 } } };
        await Call(receiver,path+"/receive",receipt);
        var retry = await Call(receiver,path+"/receive",receipt);
        await using (var connection = await db.Source.OpenConnectionAsync())
        await using (var tx = await connection.BeginTransactionAsync())
        await using (var cmd = connection.CreateCommand())
        {
            cmd.Parameters.AddWithValue("actor",Id(auth.GetProperty("user")));
            cmd.Parameters.AddWithValue("receipt",receipt.id);
            cmd.CommandText = """
                SELECT set_config('app.actor_id', @actor::text, true);
                SELECT set_config('app.tenant_id',tenant_id::text,true),
                       set_config('app.company_id',company_id::text,true) FROM identity.company_user;
                """;
            await cmd.ExecuteNonQueryAsync();
            cmd.CommandText = """
                SELECT count(*) FROM audit.revision r, jsonb_array_elements(r.changes) AS item
                WHERE r.actor_id = @actor AND item->>'entity' = 'StockDocument'
                  AND item->'snapshot'->>'Id' = @receipt::text AND item->>'action' = 'Added'
                """;
            Assert.Equal(1L,await cmd.ExecuteScalarAsync());
        }
        Assert.Equal("SR2",Value(Assert.Single(retry.GetProperty("items")[0].GetProperty("pendingLots").EnumerateArray()),"code"));
        var loss = new { id=Ids.New(),notes="Perda documentada",items=new[] { new { productId,quantity=1,expectedPending=2,lots=new[] { two } } } };
        await Call(c,path+"/loss",loss,409);
        var confirmed = loss with { items=new[] { loss.items[0] with { expectedPending=1 } } };
        await Call(c,path+"/loss",confirmed);
        await Call(c,path+"/loss",confirmed);
        await Call(c,inventory+"/close",new {});
        Assert.Equal("0.0000",Value(await Balance(c,fromWarehouseId,productId),"quantity"));
        Assert.Equal("1.0000",Value(await Balance(c,toWarehouseId,productId),"quantity"));
        Assert.Equal("completed",Value(await Call(c,path),"status"));
    }

    /// <summary>Checks that justified loss closes the remaining transfer without a destination receipt.</summary>
    [Fact]
    public async Task TransitLossClosesOnlyJustifiedRemainderWithoutCreditingDestination()
    {
        using var c = await Shop("820012350003");
        var (fromWarehouseId,productId) = await StockItem(c);
        await Call(c, "../billing/plan/trial", new {});
        var storeId = await Create(c,"stores",new { name="Filial" });
        var toWarehouseId = Id((await Call(c,"../warehouses?storeId="+storeId))[0]);
        await Adjust(c,fromWarehouseId,productId,20,10);
        var id = await Create(c,"stock/transfers",new { fromWarehouseId,toWarehouseId,
            items=new[] { new { productId,quantity=20 } } });
        var path = "../stock/transfers/"+id;
        await Call(c,path+"/dispatch",new {});
        await Call(c,path+"/receive",new { id=Ids.New(),items=new[] { new { productId,quantity=17 } } });
        var loss = new { id=Ids.New(),notes="Extravio confirmado",items=new[] { new { productId,quantity=3 } } };
        await Call(c,path+"/loss",loss with { notes="" },422);
        await Call(c,path+"/loss",loss with { items=new[] { new { productId,quantity=4 } } },409);
        await Call(c,path+"/loss",loss);
        var result = await Call(c,path+"/loss",loss);
        Assert.Equal("completed",Value(result,"status"));
        Assert.Equal("3.0000",Value(result.GetProperty("items")[0],"lost"));
        Assert.Equal("17.0000",Value(await Balance(c,toWarehouseId,productId),"quantity"));
        Assert.Equal("0.0000",Value(await Balance(c,fromWarehouseId,productId),"quantity"));
    }

    /// <summary>Requires submission and approval of a blind count and permits recounts.</summary>
    [Fact]
    public async Task BlindCountRequiresSubmissionAndApprovalAndSupportsRecount()
    {
        using var c = await Shop("820012350001");
        var (warehouseId,productId) = await StockItem(c);
        await Adjust(c,warehouseId,productId,10,4);
        var id = await Create(c,"inventory-counts/blind",new { warehouseId });
        var path = "../inventory-counts/"+id;
        var started = await Call(c,path+"/start",new {});
        Assert.True(started.GetProperty("blind").GetBoolean());
        Assert.Equal(JsonValueKind.Null,started.GetProperty("items")[0].GetProperty("expectedQuantity").ValueKind);
        var reason = new { notes = "Conferência física" };
        await Call(c,path+"/submit",reason,409);
        // Exercises a count step for the current test document.
        async Task Count(int qty)
        {
            using var reply = await c.PutAsJsonAsync(path+"/items",new { items = new[] { new { productId,countedQuantity = qty } } });
            reply.EnsureSuccessStatusCode();
            var item = (await Call(c,path)).GetProperty("items")[0];
            Assert.Equal(JsonValueKind.Null,item.GetProperty("difference").ValueKind);
            await Call(c,path+"/close",new {},409);
            Assert.Equal("pending_approval",Value(await Call(c,path+"/submit",reason),"status"));
        }
        await Count(8);
        await Adjust(c,warehouseId,productId,1,4,409);
        await Call(c,path+"/recount",new {});
        await Count(9);
        Assert.Equal("10.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
        await Call(c,path+"/approve",new {});
        await Call(c,path+"/approve",new {},409);
        Assert.Equal("9.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
    }

    /// <summary>Checks lot balances after partial consumption and rejects changed retries.</summary>
    [Fact]
    public async Task PartialConsumptionPreservesRemainingLotsAndRejectsReplayChanges()
    {
        using var c = await Shop("820012350002");
        var (warehouseId,productId) = await StockItem(c,"lot");
        var next = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        await Adjust(c,warehouseId,productId,10,4,lots:[new { code="A",quantity=4,expirationDate=next },
            new { code="B",quantity=6,expirationDate=next.AddDays(50) }]);
        var alerts = await Call(c,$"../stock/lots?inStock=true&expiresBefore={next:yyyy-MM-dd}");
        Assert.True(Assert.Single(alerts.EnumerateArray()).GetProperty("expiringSoon").GetBoolean());
        var id = await Create(c,"stock/reservations",new { warehouseId,items = new[] { new { productId,quantity=8 } } });
        var path = "../stock/reservations/"+id;
        var part = new { id=Ids.New(),items=new[] { new { productId,quantity=5,expectedPending=8 } } };
        await Call(c,path+"/consume",part);
        var retry = await Call(c,path+"/consume",part);
        Assert.Equal("3.0000",Value(retry.GetProperty("items")[0],"remaining"));
        await Call(c,path+"/consume",part with { items=new[] { new { productId,quantity=2,expectedPending=8 } } },409);
        await Call(c,path+"/consume",part with { id=Ids.New() },409);
        Assert.Equal("2.0000",Value(await Balance(c,warehouseId,productId),"available"));
        await Call(c,path+"/release",new {});
        Assert.Equal("5.0000",Value(await Balance(c,warehouseId,productId),"available"));
    }

    /// <summary>Reconciles weighted valuation, transfers, reversals and synchronization.</summary>
    [Fact]
    public async Task StockWeightedCostTransferReversalAndSync()
    {
        using var c = await Shop("820012340001");
        var (w,p) = await StockItem(c);
        await Adjust(c,w,p,100,10);
        await Adjust(c,w,p,50,16);
        Assert.Equal("12.0000", Value(await Balance(c,w,p), "averageCost"));
        await Adjust(c,w,p,-30);
        await Adjust(c,w,p,80,15);
        var balance = await Balance(c,w,p);
        Assert.Equal("13.2000",Value(await Call(c,"../products/" + p),"averageCost"));
        Assert.Equal("13.2000", Value(balance, "averageCost"));
        var storeId = balance.GetProperty("storeId").GetGuid();
        var to = await Create(c, "warehouses", new { storeId, code = "D2", name = "Loja", isDefault = true });
        var transfer = await Create(c, "stock/transfers", new { fromWarehouseId = w, toWarehouseId = to,
            items = new[] { new { productId = p, quantity = 20 } } });
        var path = $"../stock/transfers/{transfer}/complete";
        await Call(c, path, new {});
        await Call(c, path, new {}, 409);
        Assert.Equal("180.0000", Value(await Balance(c,w,p), "quantity"));
        Assert.Equal("20.0000", Value(await Balance(c,to,p), "quantity"));
        Assert.Equal("13.2000", Value(await Balance(c,to,p), "averageCost"));
        var adjustment = await Adjust(c,to,p,-1);
        var movement = Id(adjustment.GetProperty("movements")[0]);
        await db.CheckImmutable(movement);
        var reverse = $"../stock/movements/{movement}/reverse";
        await Call(c, reverse, new {});
        await Call(c, reverse, new {}, 409);
        var history = (await Call(c, $"../products/{p}/movements")).EnumerateArray();
        Assert.Equal(200m, history.Sum(m => (Value(m,"direction") == "in" ? 1 : -1) *
            decimal.Parse(Value(m,"quantity"), System.Globalization.CultureInfo.InvariantCulture)));
        var rows = (await Call(c,"../sync/changes")).GetProperty("changes").EnumerateArray();
        Assert.Equal(2, rows.Count(x => Value(x,"entity") == "stock_balance"));
        Assert.Equal(HttpStatusCode.NoContent, (await c.PutAsJsonAsync("../stock/balances/" + Id(balance) + "/location",
            new { location = "A-01" })).StatusCode);
        Assert.Equal("A-01", Value(await Balance(c,w,p), "location"));
    }

    /// <summary>Exercises competing stock writes and the offline conflict path.</summary>
    [Fact]
    public async Task StockConcurrencyAndOfflineReview()
    {
        using var c = await Shop("820012340002");
        var (warehouseId,productId) = await StockItem(c);
        await Adjust(c,warehouseId,productId,1,9);
        var input = new { warehouseId, reason = "loss", items = new[] { new { productId, quantity = 1 } } };
        const string path = "../stock/adjustments";
        var replies = await Task.WhenAll(c.PostAsJsonAsync(path,input), c.PostAsJsonAsync(path,input));
        Assert.Equal(new[] { 201, 409 }, replies.Select(r => (int)r.StatusCode).Order());
        var pending = new { input.warehouseId, input.reason, input.items, id = Ids.New(), offline = true };
        await Call(c,path,pending,202);
        await Call(c,path,pending,202);
        await Call(c,path,pending with { reason = "initial" },409);
        Assert.Single((await Call(c,"../stock/reviews")).EnumerateArray());
        await Adjust(c,warehouseId,productId,2);
        await Call(c,$"../stock/reviews/{pending.id}/retry",new {});
        await Call(c,path,pending);
        Assert.Equal("1.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
        var repeated = pending with { id = Ids.New() };
        var results = await Task.WhenAll(c.PostAsJsonAsync(path,repeated),c.PostAsJsonAsync(path,repeated));
        Assert.Equal(new[] { 200, 201 }, results.Select(r => (int)r.StatusCode).Order());
        Assert.Equal("0.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
    }

    /// <summary>Checks that count and reservation processing preserve intervening movements.</summary>
    [Fact]
    public async Task StockReservationAndOpenCountPreserveSubsequentMovements()
    {
        using var c = await Shop("820012340003");
        var (warehouseId,productId) = await StockItem(c);
        await Adjust(c,warehouseId,productId,10,7);
        // Creates the reservation used by the competing stock operations.
        async Task<Guid> Reserve(int quantity) => await Create(c,"stock/reservations",new { warehouseId,
            items = new[] { new { productId, quantity } } });
        var sale = await Reserve(4);
        var service = await Reserve(2);
        await Adjust(c,warehouseId,productId,-5,status:409);
        await Call(c,$"../stock/reservations/{sale}/consume",new {});
        Assert.Equal("4.0000",Value(await Balance(c,warehouseId,productId),"available"));
        await Call(c,$"../stock/reservations/{service}/release",new {});
        await Adjust(c,warehouseId,productId,94,7);
        var count = await Create(c,"inventory-counts",new { warehouseId, freeze = false });
        var path = $"../inventory-counts/{count}";
        await Call(c,path+"/start",new {});
        var counts = new { items = new[] { new { productId, countedQuantity = "98" } } };
        Assert.Equal(HttpStatusCode.OK,(await c.PutAsJsonAsync(path+"/items",counts)).StatusCode);
        await Adjust(c,warehouseId,productId,-5);
        await Call(c,path+"/close",new {});
        Assert.Equal("93.0000",Value(await Balance(c,warehouseId,productId),"quantity"));
        var frozen = await Create(c,"inventory-counts",new { warehouseId });
        await Call(c,$"../inventory-counts/{frozen}/start",new {});
        await Adjust(c,warehouseId,productId,-1,status:409);
        await Call(c,$"../inventory-counts/{frozen}/cancel",new {});
    }

    /// <summary>Verifies earliest-expiry allocation and serial-level tracking.</summary>
    [Fact]
    public async Task StockFefoAndIndividualSerials()
    {
        using var c = await Shop("820012340004");
        var (w,p) = await StockItem(c,"lot");
        var next = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(10));
        await Adjust(c,w,p,10,3,lots:[new { code = "B", expirationDate = next.AddDays(1), quantity = 6 },
            new { code = "A", expirationDate = next, quantity = 4 }]);
        var result = await Adjust(c,w,p,-5);
        var batches = result.GetProperty("movements")[0].GetProperty("lots");
        Assert.Equal("A",Value(batches[0],"code"));
        Assert.Equal("4.0000",Value(batches[0],"quantity"));
        var lotId = Value(batches[0],"lotId");
        Assert.Equal(2,(await Call(c,"../stock/lots/" + lotId + "/trace")).GetProperty("events").GetArrayLength());
        var page = await Call(c, $"../stock/lots?productId={p}&page=1&size=1");
        Assert.Equal(1, page.GetArrayLength());
        Assert.Equal("B", Value(page[0], "code"));
        var (_, serial) = await StockItem(c,"serial");
        object[] pick = [new { code = "S1", quantity = 1 }];
        await Adjust(c,w,serial,1,5,lots:pick);
        await Adjust(c,w,serial,1,5,409,pick);
        await Adjust(c,w,serial,-1,lots:pick);
        await Adjust(c,w,serial,-1,status:409,lots:pick);
    }

    /// <summary>Checks partial receipt deduplication and warehouse isolation.</summary>
    [Fact]
    public async Task StockPartialReceiptsAreIdempotentAndScoped()
    {
        using var c = await Shop("820012340005");
        var (fromWarehouseId,productId) = await StockItem(c);
        var first = (await Call(c,"me")).GetProperty("stores")[0].GetGuid();
        await Call(c, "../billing/plan/trial", new {});
        var storeId = await Create(c,"stores",new { name = "Filial" });
        var toWarehouseId = Id((await Call(c,"../warehouses?storeId=" + storeId))[0]);
        await Adjust(c,fromWarehouseId,productId,20,10);
        await Adjust(c,toWarehouseId,productId,3,20);
        var transfer = await Create(c,"stock/transfers",new { fromWarehouseId,toWarehouseId,
            items = new[] { new { productId, quantity = 20 } } });
        var path = "../stock/transfers/" + transfer;
        await Call(c,path+"/dispatch",new {});
        var receipt = new { id = Ids.New(), items = new[] { new { productId, quantity = 17 } } };
        var delivery = await Call(c,path+"/receive",receipt);
        Assert.Equal("3.0000",Value(delivery.GetProperty("items")[0],"inTransit"));
        await Call(c,path+"/receive",receipt);
        var partial = await Balance(c,toWarehouseId,productId);
        Assert.Equal("20.0000",Value(partial,"quantity"));
        Assert.Equal("11.5000",Value(partial,"averageCost"));
        var final = new { id = Ids.New(), items = new[] { new { productId, quantity = 3 } } };
        await Call(c,path+"/receive",final);
        await Call(c,path+"/receive",final);
        Assert.Equal("23.0000",Value(await Balance(c,toWarehouseId,productId),"quantity"));
        var role = (await Call(c,"../roles")).EnumerateArray().Single(r => Value(r,"code") == "seller");
        var email = Email("inventory-seller");
        await Create(c,"users/invitations",new { email, storeIds = new[] { first }, roleIds = new[] { Id(role) } });
        using var seller = Client();
        Use(seller,await Call(seller,"invitations/" + await Link(email,"invite") + "/accept",
            new { name = "Teste", password = Password }));
        await Call(seller,"../warehouses/" + toWarehouseId,status:404);
        await Call(seller,path,status:403);
        Assert.Empty((await Call(seller,"../stock/balances?storeId=" + storeId)).EnumerateArray());
        var visible = await Balance(seller,fromWarehouseId,productId);
        Assert.Equal(JsonValueKind.Null,visible.GetProperty("averageCost").ValueKind);
        var feed = (await Call(seller,"../sync/changes")).GetProperty("changes").EnumerateArray();
        var change = Assert.Single(feed,x => Value(x,"entity") == "stock_balance");
        Assert.Equal(JsonValueKind.Null,change.GetProperty("data").GetProperty("averageCost").ValueKind);
        await Adjust(seller,fromWarehouseId,productId,1,status:403);
    }

    /// <summary>Ensures an expired allocation blocks the entire stock operation.</summary>
    [Fact]
    public async Task StockExpirationBlocksVariantAndAtomicRollback()
    {
        using var c = await Shop("820012340006");
        var (warehouseId,productId) = await StockItem(c);
        var sizeId = await Create(c,"sizes",new { name = "XL" });
        var variantId = await Create(c,"variants",new { productId, sizeId, sku = "XL-01", salePrice = 12 });
        await Adjust(c,warehouseId,productId,10,4);
        var input = new { productId, variantId, quantity = 5 };
        var entry = new { warehouseId, reason = "initial", items = new[] { input } };
        await Call(c,"../stock/adjustments",entry,201);
        var path = "../stock/balances?variantId=" + variantId;
        var balance = (await Call(c,path))[0];
        Assert.Equal("5.0000", Value(balance,"quantity"));
        var hold = new { warehouseId, items = new[] { input with { quantity = 2 } } };
        var block = await Create(c,"stock/blocks",hold);
        Assert.Equal("3.0000",Value((await Call(c,path))[0],"available"));
        await Call(c,"../stock/blocks/" + block + "/release",new {});
        await Create(c,"stock/reservations",new { warehouseId,hold.items,expiresAt = DateTime.UtcNow.AddSeconds(1) });
        await Task.Delay(1100);
        Assert.Equal("5.0000",Value((await Call(c,path))[0],"available"));
        var invalid = new { warehouseId, reason = "loss", items = new[] { input, input } };
        await Call(c,"../stock/adjustments",invalid,409);
        Assert.Equal("5.0000",Value((await Call(c,path))[0],"quantity"));
        Assert.Single((await Call(c,"../stock/movements?variantId=" + variantId)).EnumerateArray());
    }
}
