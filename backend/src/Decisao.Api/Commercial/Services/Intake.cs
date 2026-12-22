using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class WorkOrderService(CommercialContext context,
    FinanceService financeService,
    InventoryService inventoryService,
    SalesService salesService) : CommercialService(context)
{
    /// <summary>Queries work orders under the current commercial scope.</summary>
    internal IQueryable<WorkOrder> Jobs()
    {
        var all = can("service_orders.view_all");
        return Finance<WorkOrder>().Where(x => stores.Any(s => s.Id == x.StoreId) &&
            (all || x.AttendantId == db.Scope.ActorId || x.TechnicianId == db.Scope.ActorId));
    }
    /// <summary>Resolves one accessible work order by ID.</summary>
    private async Task<WorkOrder> Job(Guid id) =>
        await Jobs().SingleOrDefaultAsync(x => x.Id == id, Ct) ?? throw Missing();
    /// <summary>Restores the saved work order details for further processing.</summary>
    private static WorkDetails Details(WorkOrder w) => JsonSerializer.Deserialize<WorkDetails>(w.Details)!;
    /// <summary>Builds the human-readable service order reference.</summary>
    private static string JobCode(WorkOrder w) => $"OS-{w.Number:D6}";
    /// <summary>Resolves the technician responsible for the work.</summary>
    private async Task<CompanyUser> Technician(Guid id, Guid store)
    {
        // Open the company directory only for this membership lookup.
        var directory = id != db.Scope.ActorId;
        if (directory)
            await db.Database.ExecuteSqlRawAsync("SELECT set_config('app.directory', 'on', true)", Ct);
        try
        {
            var links = db.Set<StoreUser>();
            return await db.Set<CompanyUser>().AsNoTracking().SingleOrDefaultAsync(x => x.TenantId == Tenant && x.CompanyId == Company &&
                x.UserId == id && x.Active && (x.AllStores || links.Any(y => y.UserId == id && y.TenantId == Tenant &&
                    y.CompanyId == Company && y.StoreId == store && !y.Disabled)), Ct) ?? throw Invalid("technicianId");
        }
        finally
        {
            if (directory)
                await db.Database.ExecuteSqlRawAsync("SELECT set_config('app.directory', 'off', true)", Ct);
        }
    }

    /// <summary>Validates intake checklist answers against the expected questions.</summary>
    private async Task<AnswerCopy[]> Answers(Answer[]? input, bool offline)
    {
        input ??= [];
        if (input.Length > 200 || input.Any(a => a == null) || input.DistinctBy(a => a.QuestionId).Count() != input.Length)
            throw Invalid("answers");
        var questions = await Rows<ServiceOrderQuestion>().Where(x => x.Active).OrderBy(x => x.Position).ThenBy(x => x.Id).ToListAsync(Ct);
        if (input.Any(a => !questions.Any(q => q.Id == a.QuestionId))) throw Invalid("answers");
        var result = new List<AnswerCopy>();
        foreach (var q in questions)
        {
            var given = input.SingleOrDefault(x => x.QuestionId == q.Id);
            var value = given?.Value?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                if (q.Required && !offline) throw Invalid("answers");
                continue;
            }
            value = q.AnswerType switch
            {
                "yes_no" => value.ToLowerInvariant() switch
                {
                    "sim" or "s" or "true" or "yes" => "Sim",
                    "não" or "nao" or "n" or "false" or "no" => "Não",
                    _ => throw Invalid("answers")
                },
                "choice" => q.Options.FirstOrDefault(x => string.Equals(x,value,StringComparison.OrdinalIgnoreCase)) ?? throw Invalid("answers"),
                _ => Text(value,"answers",2000)
            };
            result.Add(new(Child(given!.Id ?? Guid.Empty),result.Count + 1,q.Id,q.Question,q.AnswerType,value));
        }
        return result.ToArray();
    }

    /// <summary>Associates received equipment with its service history.</summary>
    private async Task<Equipment[]> Identify(WorkOrder w, Equipment[] equipment)
    {
        if (equipment.Length > 50 || equipment.Any(x => x == null)) throw Invalid("equipments");
        var result = new List<Equipment>();
        foreach (var item in equipment)
        {
            if (!string.IsNullOrWhiteSpace(item.PasswordHint) || item.Mileage < 0) throw Invalid("equipments");
            var plate = string.IsNullOrWhiteSpace(item.LicensePlate) ? null : Text(item.LicensePlate,"licensePlate",16).ToUpperInvariant().Replace("-", "");
            var serial = string.IsNullOrWhiteSpace(item.SerialNumber) ? null : Text(item.SerialNumber,"serialNumber",120).ToUpperInvariant();
            var assets = Finance<ServiceAsset>().Where(x => x.CustomerId == w.CustomerId);
            var asset = item.AssetId is Guid aid ? await assets.SingleOrDefaultAsync(x => x.Id == aid,Ct) ?? throw Missing()
                : await assets.FirstOrDefaultAsync(x => serial != null && x.SerialNumber == serial || plate != null && x.LicensePlate == plate, Ct);
            if (asset == null)
                asset = Book(new ServiceAsset { CustomerId = w.CustomerId, EquipmentType = Text(item.EquipmentType,"equipmentType"),
                    Brand = item.Brand, Model = item.Model, SerialNumber = serial, LicensePlate = plate, Imei = item.Imei });
            if (serial != null && serial != asset.SerialNumber || plate != null && plate != asset.LicensePlate ||
                result.Any(x => x.AssetId == asset.Id)) throw Invalid("assetId");
            if (!await Finance<AssetVisit>().AnyAsync(x => x.AssetId == asset.Id && x.WorkOrderId == w.Id,Ct))
                Book(new AssetVisit { AssetId = asset.Id, WorkOrderId = w.Id });
            result.Add(item with { Id = Child(item.Id ?? Guid.Empty), AssetId = asset.Id, EquipmentType = asset.EquipmentType,
                Brand = asset.Brand, Model = asset.Model, SerialNumber = asset.SerialNumber, LicensePlate = asset.LicensePlate, Imei = asset.Imei });
        }
        return result.ToArray();
    }

    /// <summary>Converts work order charges into sale input for shared pricing and billing.</summary>
    private static Sale AsSale(WorkOrder w) => new()
    {
        Id = w.Id, ServiceOrderId = w.Id, WarehouseId = w.WarehouseId, StoreId = w.StoreId,
        CustomerId = w.CustomerId, IssueDate = Today, Lines = w.Lines, Status = w.StockReserved ? "confirmed" : "draft"
    };

    /// <summary>Prices parts and services for the current estimate.</summary>
    private async Task<WorkDetails> PriceJob(WorkOrder w, WorkDetails details, WorkItem[] items)
    {
        if (items.Length > 500 || items.Any(x => x == null)) throw Invalid("items");
        Number(details.DiscountAmount, "discountAmount");
        Number(details.OtherAmount, "otherAmount");
        if (items.Length == 0)
        {
            if (details.DiscountAmount != 0) throw Invalid("discountAmount");
            w.Total = details.OtherAmount;
            w.Lines = "[]";
            return details with { Info = [] };
        }
        var sale = AsSale(w);
        var lines = items.Select(x => new SaleItem(x.ProductId,x.Quantity,x.Id,x.VariantId,x.PackageId,x.UnitPrice,
            DiscountAmount: x.DiscountAmount ?? 0, Lots: x.Lots)).ToArray();
        await salesService.PriceSale(sale, new SaleInput(w.StoreId,lines,CustomerId:w.CustomerId,
            GeneralDiscountAmount:details.DiscountAmount,OtherAmount:details.OtherAmount), false);
        var sold = Parse<SoldLine>(sale.Lines);
        var info = new List<LineInfo>();
        for (int i = 0; i < items.Length; ++i)
        {
            var item = items[i];
            var product = await Find<Product>(item.ProductId);
            var techId = item.TechnicianId ?? w.TechnicianId;
            if (techId != w.TechnicianId && techId != db.Scope.ActorId) Require("service_orders.assign");
            var tech = techId is Guid user ? await Technician(user, w.StoreId) : null;
            var percent = item.CommissionPercent ?? tech?.CommissionPercent ?? 0;
            if (item.CommissionPercent != null) Require("service_orders.assign");
            Number(percent, "commissionPercent", 4);
            if (percent > 100 || percent > 0 && tech == null) throw Invalid("commissionPercent");
            sold[i] = sold[i] with { CommissionPercent = percent };
            info.Add(new(sold[i].Id,product.Kind,techId,product.ServiceCode,item.TechnicianId.HasValue,item.CommissionPercent.HasValue));
        }
        w.Lines = Serialize(sold);
        w.Total = sale.Total;
        return details with { Info = info.ToArray() };
    }

    /// <summary>Persists the intake or revised estimate with offline replay checks.</summary>
    internal async Task<IResult> SaveWork(WorkInput input, Guid? id = null)
    {
        Require(id.HasValue ? "service_orders.update" : "service_orders.create");
        await Lock();
        if (input.OfflineAt.HasValue)
        {
            Require("service_orders.offline");
            if (input.Id == null || input.OfflineAt > DateTimeOffset.UtcNow.AddMinutes(5)) throw Invalid("offlineAt");
        }
        if (input.Id is Guid key && (!Ids.IsV7(key) || id != null && key != id)) throw Invalid("id");
        var hash = SalesHash(input);
        if (!id.HasValue && input.Id != null && await Jobs().SingleOrDefaultAsync(x => x.Id == input.Id, Ct) is { } replay)
        {
            if (replay.AttendantId != db.Scope.ActorId || replay.Fingerprint != hash) throw Conflict("operation_conflict");
            return Results.Ok(WorkView(replay));
        }
        if (input.Priority is not ("low" or "normal" or "high" or "urgent") ||
            input.ServiceLocation is not ("in_store" or "on_site" or "remote") || input.WarrantyDays is < 0 or > 3650)
            throw Invalid("serviceOrder");
        var store = await stores.SingleOrDefaultAsync(x => x.Id == input.StoreId, Ct) ?? throw Missing();
        var site = input.WarehouseId is Guid warehouse ? await inventoryService.SiteFor(warehouse) : await inventoryService.DefaultWarehouse(store.Id);
        if (site.StoreId != store.Id) throw Invalid("warehouseId");
        var client = await Find<Partner>(input.CustomerId);
        if (!client.Active || !client.IsCustomer) throw Invalid("customerId");
        var w = id.HasValue ? await Job(id.Value) : Book(new WorkOrder { Id = input.Id ?? Ids.New(),
            Number = 1 + (await Finance<WorkOrder>().MaxAsync(x => (long?)x.Number,Ct) ?? 0),
            StoreId = store.Id, WarehouseId = site.Id, AttendantId = db.Scope.ActorId, CustomerId = client.Id,
            OfflineAt = input.OfflineAt?.UtcDateTime, OpenedAt = input.OfflineAt?.UtcDateTime ?? DateTime.UtcNow,
            WarrantyOf = input.WarrantyOf, Fingerprint = hash });
        if (w.Status is not ("open" or "diagnosing") || w.StoreId != store.Id || w.CustomerId != client.Id ||
            w.WarehouseId != site.Id || input.AttendantId != null && input.AttendantId != w.AttendantId) throw Conflict();
        if (input.TechnicianId != w.TechnicianId)
        {
            if (id.HasValue || input.TechnicianId != db.Scope.ActorId) Require("service_orders.assign");
            if (input.TechnicianId is Guid tech) await Technician(tech,store.Id);
            w.TechnicianId = input.TechnicianId;
        }
        w.Priority = input.Priority;
        w.PromisedAt = input.PromisedAt?.UtcDateTime;
        await Reference<PaymentTerm>(input.PaymentTermId,"paymentTermId");
        w.PaymentTermId = input.PaymentTermId;
        var before = id.HasValue ? Details(w) : null;
        var equipment = input.Equipments == null && before != null ? before.Equipments : await Identify(w,input.Equipments ?? []);
        if (w.WarrantyOf is Guid prior)
        {
            var origin = await Job(prior);
            if (origin.Status != "delivered" || origin.CustomerId != w.CustomerId || origin.WarrantyUntil == null ||
                origin.WarrantyUntil < Today || equipment.Length == 0 ||
                equipment.Any(x => !Details(origin).Equipments.Any(y => y.AssetId == x.AssetId))) throw Invalid("warrantyOf");
        }
        var answers = input.Answers == null && before != null ? before.Answers : await Answers(input.Answers,input.OfflineAt != null);
        var template = await Rows<ContractTemplate>().SingleOrDefaultAsync(x => x.Kind == "service_order",Ct);
        var details = new WorkDetails(client.Name,client.Email,client.Document,input.ContactName ?? client.Name,
            input.ContactPhone ?? client.Phone,input.ServiceLocation,input.ServiceAddress,input.ReportedIssue ?? "",
            input.Diagnosis,input.Solution,input.InternalNotes,input.CustomerNotes,input.WarrantyDays ?? 30,
            input.DiscountAmount,input.OtherAmount,equipment,answers,[],before?.ContractName ?? template?.Name ?? "Contrato de prestação de serviços",
            before?.ContractBody ?? template?.Body ?? "{{os.codigo}} · {{cliente.nome}} · {{os.equipamentos}} · {{os.total}}",store.Name);
        if (id.HasValue) w.Revision++;
        if (before != null && input.Items == null && Parse<SoldLine>(w.Lines).Length > 0)
            throw Invalid("items");
        w.Details = Serialize(await PriceJob(w,details,input.Items ?? []));
        if (!id.HasValue) RecordStep(w,null,"open",null);
        return id.HasValue ? Results.NoContent() : Results.Json(WorkView(w),statusCode:201);
    }
}
