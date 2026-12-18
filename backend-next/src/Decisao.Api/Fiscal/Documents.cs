using System.Text.Json.Serialization;
using Decisao.Nfce;
using System.Security.Cryptography;
using System.Text.Json;
using Decisao.Api.Commercial;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Decisao.Domain.Fiscal;
using Decisao.Domain.Tax;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record DocumentInput(Guid Id, string Model, string Destination, string Recipient,
    Guid? SaleId = null, Guid? ServiceOrderId = null, Guid? SeriesId = null, string? Municipality = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Layout? Nfe = null);
internal sealed record StepInput(Guid Id, string Action, string? Reason = null);

internal sealed partial class FiscalService
{
    private static object Summary(LocalDocument d) => new { d.Id, d.Model, d.SaleId, d.Status, d.Revision,
        d.Digest, d.Protocol, d.CreatedAt, simulation = true };

    internal async Task<IResult> Documents(Guid store, string? status)
    {
        if (await Check(store,"read") is { } error) return error;
        var rows = await Rows<LocalDocument>(store).Where(x => status == null || x.Status == status)
            .OrderByDescending(x => x.CreatedAt).Take(100).Select(x => new { x.Id,x.Model,x.SaleId,x.Status,
                x.Revision,x.Digest,x.Protocol,x.CreatedAt,simulation = true }).ToArrayAsync(Ct);
        return Results.Ok(rows);
    }

    internal async Task<IResult> Document(Guid store, Guid id, bool xml = false)
    {
        if (await Check(store,"read") is { } error) return error;
        if (await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == id,Ct) is not { } doc) return Missing();
        if (xml)
        {
            if (doc.SignedXml == null) return Missing();
            if (doc.Digest != Digest(doc.SignedXml)) return Error(409,"archive_mismatch");
            return Results.Content(doc.SignedXml,"application/xml");
        }
        var events = await Rows<DocumentEvent>(store).Where(x => x.DocumentId == id).OrderBy(x => x.Revision)
            .Select(x => new { x.Id,x.ActorId,x.Revision,x.Action,x.Status,x.Reason,x.Protocol,x.CreatedAt }).ToArrayAsync(Ct);
        return Results.Ok(new { document = Summary(doc), snapshot = JsonSerializer.Deserialize<JsonElement>(doc.Snapshot), events });
    }

    private Task CommercialLock() => db.Database.ExecuteSqlAsync(
        $"SELECT pg_advisory_xact_lock(hashtextextended({CompanyId.ToString()}, 73))",Ct);
    private IQueryable<Sale> Sources(Guid store) => db.Set<Sale>().Where(x => x.TenantId == Tenant &&
        x.CompanyId == CompanyId && x.StoreId == store);

    internal async Task<IResult> RequestDocument(Guid store, DocumentInput input, OfflineNote? offline = null)
    {
        if (await Check(store,"issue") is { } error) return error;
        if (!Ids.IsV7(input.Id) || input.Model is not ("55" or "65" or "nfse") ||
            input.SaleId.HasValue == input.ServiceOrderId.HasValue) return Error(422,"invalid_document");
        if (offline != null && await CheckRegisteredTerminal(offline.TerminalId) is { } denied) return denied;
        var request = offline == null ? JsonSerializer.Serialize(input,Wire) :
            JsonSerializer.Serialize(new { input.Nfe,offline.Id,offline.SaleId,offline.SeriesId,offline.TerminalId,
                offline.Number,offline.Revision,offline.NumericCode,offline.IssuedAt,offline.Contingency,offline.Digest },Wire);
        if (await Rows<DocumentEvent>(store).AnyAsync(x => x.Id == input.Id && x.DocumentId != input.Id,Ct))
            return Error(409,"event_conflict");
        if (await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == input.Id,Ct) is { } prior)
        {
            if (prior.Request != request) return Error(409,"document_conflict");
            if (offline != null && (prior.SignedXml != offline.SignedXml || prior.Digest != offline.Digest ||
                !await Rows<DocumentEvent>(store).AnyAsync(x => x.DocumentId == input.Id && x.ActorId == db.Scope.ActorId &&
                    x.Action == "accept_offline",Ct))) return Error(409,"offline_archive_mismatch");
            return Results.Ok(Summary(prior));
        }
        if (await Rows<FiscalReturn>(store).AnyAsync(x => x.Id == input.Id,Ct)) return Error(409,"document_conflict");
        var service = input.Model == "nfse";
        var category = service ? "service" : "goods";
        var operation = service ? "service" : "sale";
        if (service == input.SeriesId.HasValue || !ValidContext(operation,input.Destination,input.Recipient,input.Municipality))
            return Error(422,"invalid_document_context");
        if (await Rows<Issuer>(store).SingleOrDefaultAsync(Ct) is not { } issuer) return Missing();
        if (service && issuer.ServiceProvider != "national") return Error(422,"provider_missing");
        await CommercialLock();
        var source = Sources(store);
        var sale = await (input.SaleId.HasValue ? source.Where(x => x.Id == input.SaleId)
            : source.Where(x => x.ServiceOrderId == input.ServiceOrderId)).SingleOrDefaultAsync(Ct);
        if (sale == null) return Missing();
        if (sale.Status != "completed" || sale.ReturnedAmount != 0 || sale.OtherAmount != 0 && (input.Model != "55" || input.Nfe == null))
            return Error(409,"unsupported_sale");
        if (await Rows<LocalDocument>(store).AnyAsync(x => x.SaleId == sale.Id && x.Category == category &&
            x.Status != "rejected" && x.Status != "cancelled" && x.Status != "abandoned",Ct))
            return Error(409,"source_already_linked");
        var lines = JsonSerializer.Deserialize<SoldLine[]>(sale.Lines)!;
        var ids = lines.Select(x => x.Product.ProductId).Distinct().ToArray();
        var kinds = await db.Set<Product>().Where(x => x.TenantId == Tenant && x.CompanyId == CompanyId &&
            ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id,x => x.Kind,Ct);
        if (kinds.Count != ids.Length || lines.Any(x => x.Returned != 0) ||
            lines.Sum(x => x.Net) + sale.FreightAmount + sale.OtherAmount != sale.Total) return Error(409,"source_mismatch");
        var selected = lines.Where(x => (kinds[x.Product.ProductId] == "service") == service).ToArray();
        if (selected.Length == 0 || sale.FreightAmount != 0 && kinds.Values.All(k => k == "service"))
            return Error(422,"unsupported_items");
        var createdAt = offline?.IssuedAt.UtcDateTime ?? DateTime.UtcNow;
        if (offline != null && (issuer.State != "SP" || issuer.Revision != offline.Revision ||
            sale.SellerId != db.Scope.ActorId || sale.Channel is not ("desktop" or "mobile") ||
            sale.OfflineAt is not DateTime sold || Math.Abs((sold-createdAt).TotalSeconds) > 300))
            return Error(409,"offline_source_mismatch");
        object? nfe = null;
        if (input.Nfe != null)
        {
            var terminalSale = input.Model == "65" && issuer.State == "SP" && sale.Channel is ("desktop" or "mobile") && sale.OfflineAt.HasValue &&
                sale.SellerId == db.Scope.ActorId && can("sales.offline");
            if (service ||
                input.Nfe.IssuerAddress == null || string.IsNullOrWhiteSpace(issuer.StateRegistration) ||
                offline == null && !terminalSale && (sale.Channel != "counter" || sale.OfflineAt.HasValue) || selected.Length != lines.Length ||
                sale.ServiceOrderId != null)
                return Error(422,"unsupported_nfe_context");
            if (input.Nfe.IssuerAddress.Municipality != issuer.Municipality ||
                !Regions.Matches(issuer.State,issuer.Municipality) ||
                input.Nfe.CustomerAddress != null && !Regions.Matches(input.Destination,input.Nfe.CustomerAddress.Municipality))
                return Error(422,"invalid_nfe_municipality");
            var buyer = NfeBuyer.Capture(input,sale,issuer.State);
            if (buyer == null) return Error(422,"invalid_nfe_buyer_or_transport");
            var retained = input.Nfe.Retained ?? [];
            if (retained.Length > selected.Length || retained.Any(x => x == null || !x.Valid() ||
                !selected.Any(l => l.Id == x.SaleItemId)) || retained.DistinctBy(x => x.SaleItemId).Count() != retained.Length)
                return Error(422,"invalid_retained_tax");
            var local = TimeZoneInfo.ConvertTimeFromUtc(createdAt,Regions.Zone(issuer.State,issuer.Municipality));
            if (DateOnly.FromDateTime(local) != sale.IssueDate) return Error(422,"unsupported_nfe_issueDate");
            var payments = JsonSerializer.Deserialize<PaidLine[]>(sale.Payments)!;
            var settlement = NfePayments.Capture(payments,input.Nfe.Payments ?? [],sale.Total,sale.ChangeAmount);
            if (settlement == null)
                return Error(422,"unsupported_nfe_payment");
            nfe = new { layout = input.Nfe, company.LegalName, settlement, buyer,
                contingency = offline?.Contingency,
                numericCode = offline?.NumericCode ?? RandomNumberGenerator.GetInt32(10000000,100000000).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        }
        var ticket = await Rows<NumberReservation>(store).SingleOrDefaultAsync(x => x.DocumentId == input.Id,Ct);
        int? seriesNumber = null;
        if (service && ticket != null) return Error(409,"document_already_reserved");
        if (!service)
        {
            var series = await Rows<NumberSeries>(store).SingleOrDefaultAsync(x => x.Id == input.SeriesId,Ct);
            if (series == null || series.Model.ToString() != input.Model || series.TerminalId != offline?.TerminalId)
                return Error(422,"invalid_series");
            if (ticket != null && await BlockedNumber(store,ticket)) return Error(409,"number_blocked");
            seriesNumber = series.Series;
            if (offline != null)
            {
                if (ticket != null || await db.Set<NumberReservation>().AnyAsync(x => x.TenantId == Tenant &&
                    x.CompanyId == CompanyId && (x.DocumentId == input.Id || x.SeriesId == series.Id &&
                    x.Number == offline.Number),Ct)) return Error(409,"offline_number_conflict");
                series.ObserveTerminalNumber(offline.Number);
                ticket = new NumberReservation { TenantId = Tenant,CompanyId = CompanyId,StoreId = store,
                    DocumentId = input.Id,SeriesId = series.Id,Number = offline.Number,IssuerRevision = issuer.Revision };
                db.Add(ticket);
            }
            if (ticket != null && (ticket.SeriesId != series.Id || ticket.IssuerRevision != issuer.Revision))
                return Error(409,"reservation_mismatch");
            if (ticket == null)
            {
                if (series.Reserve() is not int number) return Error(409,"series_exhausted");
                ticket = new NumberReservation { TenantId = Tenant, CompanyId = CompanyId, StoreId = store,
                    DocumentId = input.Id, SeriesId = series.Id, Number = number, IssuerRevision = issuer.Revision };
                db.Add(ticket);
            }
        }
        var items = new List<object>();
        var subtotal = selected.Sum(x => x.Net);
        var freight = service ? 0 : sale.FreightAmount;
        var other = sale.OtherAmount;
        if ((freight != 0 || other != 0) && subtotal <= 0) return Error(422,"unsupported_freight");
        decimal accumulated = 0, allocated = 0, otherAllocated = 0;
        foreach (var line in selected)
        {
            accumulated += line.Net;
            var target = freight == 0 ? 0 : decimal.Round(freight * (accumulated / subtotal),2,MidpointRounding.AwayFromZero);
            var otherTarget = other == 0 ? 0 : decimal.Round(other * (accumulated / subtotal),2,MidpointRounding.AwayFromZero);
            var amounts = new ItemAmounts(line.Product.Quantity,line.Price,line.Discount + line.Share,target - allocated,otherTarget - otherAllocated);
            otherAllocated = otherTarget;
            allocated = target;
            var assessment = new Assessment(Ids.New(),sale.IssueDate,operation,input.Destination,input.Recipient,
                line.Product.ProductId,amounts,line.Product.VariantId,input.Municipality);
            var (snapshot,failure) = await Compute(store,assessment);
            if (failure != null) return failure;
            var tax = JsonSerializer.Deserialize<JsonElement>(snapshot!);
            if (input.Nfe != null)
            {
                var needsRetained = tax.GetProperty("components").EnumerateArray().Any(c =>
                    c.GetProperty("tax").GetString() == "icms" && c.GetProperty("code").GetString() == "500");
                if (needsRetained != (input.Nfe.Retained?.Any(r => r.SaleItemId == line.Id) == true))
                    return Results.Json(new { code = "retained_tax_mismatch", saleItemId = line.Id },statusCode:422);
            }
            items.Add(new { line.Id, line.Product, line.Net, tax });
        }
        var doc = new LocalDocument { Id = input.Id, TenantId = Tenant, CompanyId = CompanyId, StoreId = store,
            CreatedAt = createdAt, Model = input.Model, Category = category, SaleId = sale.Id, ReservationId = ticket?.DocumentId, Request = request,
            Snapshot = JsonSerializer.Serialize(new { simulation = true, nfe, input.Id, input.Model, sale.IssueDate,
                saleId = sale.Id, sale.ServiceOrderId, sale.CustomerName, sale.CustomerDocument, issuer = View(issuer),
                series = seriesNumber, number = ticket?.Number, items, freight, other, total = subtotal + freight + other },Wire) };
        if (offline != null && await ArchiveOffline(doc,offline,issuer.Cnpj) is { } issue) return issue;
        db.Add(doc);
        Record(doc,input.Id,offline == null ? "request" : "accept_offline",request);
        return Results.Json(Summary(doc),statusCode:201);
    }
}
