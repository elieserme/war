using System.Text.Json.Serialization;
using Decisao.Api.Fiscal.NFe;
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

    internal async Task<IResult> RequestDocument(Guid store, DocumentInput input)
    {
        if (await Check(store,"issue") is { } error) return error;
        if (!Ids.IsV7(input.Id) || input.Model is not ("55" or "65" or "nfse") ||
            input.SaleId.HasValue == input.ServiceOrderId.HasValue) return Error(422,"invalid_document");
        var request = JsonSerializer.Serialize(input,Wire);
        if (await Rows<DocumentEvent>(store).AnyAsync(x => x.Id == input.Id && x.DocumentId != input.Id,Ct))
            return Error(409,"event_conflict");
        if (await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == input.Id,Ct) is { } prior)
            return prior.Request == request ? Results.Ok(Summary(prior)) : Error(409,"document_conflict");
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
        if (sale.Status != "completed" || sale.ReturnedAmount != 0 || sale.OtherAmount != 0)
            return Error(409,"unsupported_sale");
        if (await Rows<LocalDocument>(store).AnyAsync(x => x.SaleId == sale.Id && x.Category == category &&
            x.Status != "rejected" && x.Status != "cancelled" && x.Status != "abandoned",Ct))
            return Error(409,"source_already_linked");
        var lines = JsonSerializer.Deserialize<SoldLine[]>(sale.Lines)!;
        var ids = lines.Select(x => x.Product.ProductId).Distinct().ToArray();
        var kinds = await db.Set<Product>().Where(x => x.TenantId == Tenant && x.CompanyId == CompanyId &&
            ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id,x => x.Kind,Ct);
        if (kinds.Count != ids.Length || lines.Any(x => x.Returned != 0) ||
            lines.Sum(x => x.Net) + sale.FreightAmount != sale.Total) return Error(409,"source_mismatch");
        var selected = lines.Where(x => (kinds[x.Product.ProductId] == "service") == service).ToArray();
        if (selected.Length == 0 || sale.FreightAmount != 0 && kinds.Values.All(k => k == "service"))
            return Error(422,"unsupported_items");
        var createdAt = DateTime.UtcNow;
        object? nfe = null;
        if (input.Nfe != null)
        {
            if (service || input.Destination != issuer.State || input.Recipient != "consumer" ||
                input.Nfe.IssuerAddress == null || string.IsNullOrWhiteSpace(issuer.StateRegistration) ||
                sale.Channel != "counter" || sale.OfflineAt.HasValue || selected.Length != lines.Length ||
                sale.FreightAmount != 0 || sale.ServiceOrderId != null)
                return Error(422,"unsupported_nfe_context");
            if (input.Nfe.IssuerAddress.Municipality != issuer.Municipality ||
                !Regions.Matches(issuer.State,issuer.Municipality) ||
                input.Nfe.CustomerAddress != null && !Regions.Matches(issuer.State,input.Nfe.CustomerAddress.Municipality))
                return Error(422,"invalid_nfe_municipality");
            var local = TimeZoneInfo.ConvertTimeFromUtc(createdAt,Regions.Zone(issuer.State,issuer.Municipality));
            if (DateOnly.FromDateTime(local) != sale.IssueDate) return Error(422,"unsupported_nfe_issueDate");
            var payments = JsonSerializer.Deserialize<PaidLine[]>(sale.Payments)!;
            var settlement = NfePayments.Capture(payments,input.Nfe.Payments ?? [],sale.Total,sale.ChangeAmount);
            if (settlement == null)
                return Error(422,"unsupported_nfe_payment");
            nfe = new { layout = input.Nfe, company.LegalName, settlement,
                numericCode = RandomNumberGenerator.GetInt32(10000000,100000000).ToString(System.Globalization.CultureInfo.InvariantCulture) };
        }
        var ticket = await Rows<NumberReservation>(store).SingleOrDefaultAsync(x => x.DocumentId == input.Id,Ct);
        int? seriesNumber = null;
        if (service && ticket != null) return Error(409,"document_already_reserved");
        if (!service)
        {
            var series = await Rows<NumberSeries>(store).SingleOrDefaultAsync(x => x.Id == input.SeriesId,Ct);
            if (series == null || series.Model.ToString() != input.Model || series.TerminalId.HasValue)
                return Error(422,"invalid_series");
            seriesNumber = series.Series;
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
        if (freight != 0 && subtotal <= 0) return Error(422,"unsupported_freight");
        decimal accumulated = 0, allocated = 0;
        foreach (var line in selected)
        {
            accumulated += line.Net;
            var target = freight == 0 ? 0 : decimal.Round(freight * (accumulated / subtotal),2,MidpointRounding.AwayFromZero);
            var amounts = new ItemAmounts(line.Product.Quantity,line.Price,line.Discount + line.Share,target - allocated);
            allocated = target;
            var assessment = new Assessment(Ids.New(),sale.IssueDate,operation,input.Destination,input.Recipient,
                line.Product.ProductId,amounts,line.Product.VariantId,input.Municipality);
            var (snapshot,failure) = await Compute(store,assessment);
            if (failure != null) return failure;
            items.Add(new { line.Id, line.Product, line.Net, tax = JsonSerializer.Deserialize<JsonElement>(snapshot!) });
        }
        var doc = new LocalDocument { Id = input.Id, TenantId = Tenant, CompanyId = CompanyId, StoreId = store,
            CreatedAt = createdAt, Model = input.Model, Category = category, SaleId = sale.Id, ReservationId = ticket?.DocumentId, Request = request,
            Snapshot = JsonSerializer.Serialize(new { simulation = true, nfe, input.Id, input.Model, sale.IssueDate,
                saleId = sale.Id, sale.ServiceOrderId, sale.CustomerName, sale.CustomerDocument, issuer = View(issuer),
                series = seriesNumber, number = ticket?.Number, items, freight, total = subtotal + freight },Wire) };
        db.Add(doc);
        Record(doc,input.Id,"request",request);
        return Results.Json(Summary(doc),statusCode:201);
    }
}
