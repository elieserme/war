using Decisao.Infrastructure.References;
using Decisao.Api.Auth;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record ProfileInput(string Cnpj, string State, string Municipality, string Regime, int Revision,
    string? StateRegistration = null, string? MunicipalRegistration = null, string? ServiceProvider = null);
internal sealed record SeriesInput(string Environment, int Model, int Series, Guid? TerminalId = null);
internal sealed record ReserveInput(Guid DocumentId);

internal static class FiscalRoutes
{
    /// <summary>Maps issuer, numbering, document and tax operations.</summary>
    internal static void MapFiscal(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/fiscal/establishments/{storeId:guid}");
        group.MapPost("/homologation/nfce/catalog", (Guid storeId,Guid[] ids,AuthFlow f) => f.Fiscal.TerminalCatalog(storeId,ids));
        group.MapGet("/series/{id:guid}/offline-profile", (Guid storeId,Guid id,AuthFlow f) =>
            f.Fiscal.OfflineProfileFor(storeId,id));
        group.MapPost("/homologation/nfce/contingencies", (Guid storeId,Decisao.Nfce.OfflineNote note,AuthFlow f) =>
            f.Fiscal.AcceptOffline(storeId,note));
        group.MapGet("/homologation/nfce/issues", (Guid storeId, Guid? after, AuthFlow f) =>
            f.Fiscal.RetailIssues(storeId,after));
        group.MapGet("/alert-history",(Guid storeId,Guid? before,string? filter,AuthFlow f) =>
            f.Fiscal.AlertHistory(storeId,before,filter));
        group.MapPost("/alert-history/{id:guid}/retry",(Guid storeId,Guid id,RecheckInput input,AuthFlow f) =>
            f.Fiscal.RetryAlert(storeId,id,input));
        group.MapGet("/alert-settings/expiry-options", (Guid storeId,string? term,AuthFlow f) =>
            f.Fiscal.ExpiryOptions(storeId,term));
        group.MapGet("/alert-settings", (Guid storeId,AuthFlow f) => f.Fiscal.AlertSettings(storeId));
        group.MapPut("/alert-settings", (Guid storeId,FiscalPreferences input,AuthFlow f) => f.Fiscal.AlertSettings(storeId,input));
        group.MapGet("/indicators", (Guid storeId,DateOnly from,DateOnly to,string? model,AuthFlow f) =>
            f.Fiscal.Indicators(storeId,from,to,model));
        group.MapGet("/monitor", (Guid storeId,string? model,string? filter,Guid? before,AuthFlow f) =>
            f.Fiscal.Monitor(storeId,model,filter,before));
        var nfse = group.MapGroup("/homologation/nfse/{id:guid}");
        nfse.MapPost("", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"send"));
        nfse.MapGet("", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"status"));
        nfse.MapGet("/mail", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.FiscalMailHistory(storeId,id));
        nfse.MapPost("/mail", (Guid storeId,Guid id,FiscalMailInput input,AuthFlow f) => f.Fiscal.FiscalMailHistory(storeId,id,input));
        nfse.MapGet("/danfse.pdf", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"pdf"));
        nfse.MapGet("/original/danfse.pdf", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"original-pdf"));
        nfse.MapGet("/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"xml"));
        nfse.MapPost("/replacement", (Guid storeId,Guid id,ReplaceInput input,AuthFlow f) =>
            f.Fiscal.ReplaceService(storeId,id,input));
        nfse.MapGet("/original/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"original"));
        nfse.MapGet("/original-dps/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"original-dps"));
        nfse.MapGet("/replacement/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"replacement"));
        nfse.MapPost("/cancellation", (Guid storeId,Guid id,NationalCancel input,AuthFlow f) =>
            f.Fiscal.Sefin(storeId,id,"cancel",cancel:input));
        nfse.MapGet("/cancellation/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"event"));
        nfse.MapPost("/recheck", (Guid storeId,Guid id,RecheckInput input,AuthFlow f) => f.Fiscal.Sefin(storeId,id,"recheck",input));
        var jobs = group.MapGroup("/homologation/dispatches/{id:guid}");
        jobs.MapPost("", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Dispatch(storeId,id,true));
        jobs.MapGet("", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Dispatch(storeId,id,false));
        jobs.MapPost("/cancellation", (Guid storeId,Guid id,CancelInput input,AuthFlow f) =>
            f.Fiscal.CancelRetail(storeId,id,input));
        jobs.MapGet("/cancellation", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Cancellation(storeId,id));
        jobs.MapPost("/recheck", (Guid storeId, Guid id, RecheckInput input, AuthFlow f) =>
            f.Fiscal.Recheck(storeId,id,input));
        jobs.MapGet("/receipt", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.RetailReceipt(storeId,id));
        jobs.MapGet("/processed", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Processed(storeId,id));
        jobs.MapPost("/invoice-events", (Guid storeId,Guid id,InvoiceEventInput input,AuthFlow f) =>
            f.Fiscal.InvoiceEvent(storeId,id,input));
        jobs.MapGet("/protocol", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Dispatch(storeId,id,false,true));
        var returns = group.MapGroup("/simulation/returns");
        returns.MapPost("", (Guid storeId, ReturnInput input, AuthFlow f) => f.Fiscal.IssueReturn(storeId,input));
        returns.MapGet("/{id:guid}", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.ReadReturn(storeId,id,false));
        returns.MapGet("/{id:guid}/xml", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.ReadReturn(storeId,id,true));
        var docs = group.MapGroup("/simulation/documents");
        docs.MapPost("", (Guid storeId, DocumentInput input, AuthFlow f) => f.Fiscal.RequestDocument(storeId,input));
        docs.MapGet("", (Guid storeId, string? status, AuthFlow f) => f.Fiscal.Documents(storeId,status));
        docs.MapGet("/{id:guid}", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Document(storeId,id));
        docs.MapGet("/{id:guid}/xml", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Document(storeId,id,true));
        docs.MapPost("/{id:guid}/dps", (Guid storeId, Guid id, DpsInput input, AuthFlow f) =>
            f.Fiscal.SignDps(storeId,id,input));
        docs.MapPost("/{id:guid}/events", (Guid storeId, Guid id, StepInput input, AuthFlow f) => f.Fiscal.Advance(storeId,id,input));
        group.MapGet("/tax/sales/{saleId:guid}", (Guid storeId, Guid saleId, AuthFlow f) => f.Fiscal.SaleHistory(storeId,saleId));
        group.MapPost("/tax/sales/{saleId:guid}/preview", (Guid storeId, Guid saleId, SaleTaxInput input, AuthFlow f) =>
            f.Fiscal.PreviewSale(storeId,saleId,input)).WithMetadata(new AllowedDuringBillingHold());
        group.MapPost("/tax/rules", (Guid storeId, TaxPolicy input, int? expectedVersion, AuthFlow f) =>
            f.Fiscal.Publish(storeId,input,expectedVersion));
        group.MapGet("/tax/rules", (Guid storeId, AuthFlow f) => f.Fiscal.Rules(storeId));
        group.MapPost("/tax/references/preview", (Guid storeId, string kind, AuthFlow f) =>
            f.Fiscal.PreviewReferences(storeId,kind)).WithMetadata(new AllowedDuringBillingHold());
        group.MapGet("/tax/references/history", (Guid storeId, AuthFlow f) => f.Fiscal.ReferenceLog(storeId));
        group.MapGet("/tax/references", (Guid storeId, AuthFlow f) => f.Fiscal.GetReferences(storeId));
        group.MapPost("/tax/references", (Guid storeId, ReferenceCatalog input, AuthFlow f) =>
            f.Fiscal.SaveReferences(storeId,input));
        group.MapPost("/tax/coverage/excel/export", (Guid storeId, Guid[] ids, AuthFlow f) =>
            f.Fiscal.ExportClassifications(storeId,ids)).WithMetadata(new AllowedDuringBillingHold());
        group.MapPost("/tax/coverage/excel/preview", (Guid storeId, AuthFlow f) =>
            f.Fiscal.PreviewClassifications(storeId)).WithMetadata(new AllowedDuringBillingHold());
        group.MapPost("/tax/coverage/classifications", (Guid storeId, ClassificationChange[] input, AuthFlow f) =>
            f.Fiscal.CorrectClassifications(storeId,input));
        group.MapPost("/tax/coverage/{id:guid}/classification", (Guid storeId, Guid id, ClassificationFix input, AuthFlow f) =>
            f.Fiscal.CorrectClassification(storeId,id,input));
        group.MapPost("/tax/coverage/{id:guid}/rules", (Guid storeId, Guid id, AssistedRule input, AuthFlow f) =>
            f.Fiscal.PublishFromCoverage(storeId,id,input));
        group.MapGet("/tax/coverage/history", (Guid storeId, DateOnly? from, DateOnly? to, bool? excel, AuthFlow f) =>
            f.Fiscal.ComplianceLog(storeId,from,to,excel == true));
        group.MapGet("/tax/coverage", (Guid storeId, DateOnly from, DateOnly to, string destination,
            string recipient, string? status, string? q, int? page, AuthFlow f) =>
            f.Fiscal.Coverage(storeId,from,to,destination,recipient,status,q,page ?? 0));
        group.MapPost("/tax/batch", (Guid storeId, BatchInput input, string? format, string? revision, AuthFlow f) =>
            f.Fiscal.Batch(storeId,input,format,revision));
        group.MapPost("/tax/compare", (Guid storeId, DateOnly compareTo, Assessment input, AuthFlow f) =>
            f.Fiscal.CompareTax(storeId,input,compareTo));
        group.MapPost("/tax/simulate", (Guid storeId, Assessment input, AuthFlow f) => f.Fiscal.Calculate(storeId,input,false)).WithMetadata(new AllowedDuringBillingHold());
        group.MapPost("/tax/calculations", (Guid storeId, Assessment input, AuthFlow f) => f.Fiscal.Calculate(storeId,input,true));
        group.MapGet("/tax/calculations", (Guid storeId, string? q, string? tax, DateOnly? from, DateOnly? to,
            int? page, AuthFlow f) => f.Fiscal.Calculations(storeId,q,tax,from,to,page ?? 0));
        group.MapGet("/tax/calculations/{id:guid}/export", (Guid storeId, Guid id, string format, AuthFlow f) =>
            f.Fiscal.ExportCalculation(storeId,id,format));
        group.MapGet("/tax/calculations/{id:guid}/compare/{other:guid}", (Guid storeId, Guid id, Guid other, AuthFlow f) =>
            f.Fiscal.CompareStored(storeId,id,other));
        group.MapGet("/tax/calculations/{id:guid}", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.History(storeId,id));
        group.MapGet("", (Guid storeId, AuthFlow f) => f.Fiscal.Profile(storeId));
        group.MapPut("", (Guid storeId, ProfileInput input, AuthFlow f) => f.Fiscal.Update(storeId,input));
        group.MapPut("/certificate", (Guid storeId, AuthFlow f) => f.Fiscal.Import(storeId));
        group.MapPost("/series", (Guid storeId, SeriesInput input, AuthFlow f) => f.Fiscal.AddSeries(storeId,input));
        var numbers = group.MapGroup("/series/{id:guid}");
        numbers.MapGet("/gaps",(Guid storeId,Guid id,int? after,AuthFlow f) => f.Fiscal.Gaps(storeId,id,after ?? 0));
        numbers.MapPost("/invalidations",(Guid storeId,Guid id,InvalidationInput input,AuthFlow f) =>
            f.Fiscal.Invalidate(storeId,id,input));
        numbers.MapGet("/invalidations/{requestId:guid}",(Guid storeId,Guid id,Guid requestId,AuthFlow f) =>
            f.Fiscal.Invalidation(storeId,id,requestId));
        group.MapPost("/series/{id:guid}/reservations", (Guid storeId, Guid id, ReserveInput input, AuthFlow f) =>
            f.Fiscal.Reserve(storeId,id,input));
    }
}

/// <summary>Binds fiscal requests to the authorized stores and the current request transaction.</summary>
internal sealed partial class FiscalService(AppDbContext db, Company company, IQueryable<Store> stores,
    Func<string,bool> can, HttpContext http)
{
    private CancellationToken Ct => http.RequestAborted;
    private Guid Tenant => company.TenantId;
    private Guid CompanyId => company.Id;
    /// <summary>Preserves the fiscal error code in the HTTP problem.</summary>
    private static IResult Error(int status, string code) =>
        Results.Problem(statusCode:status, extensions:new Dictionary<string,object?> { ["code"] = code });
    /// <summary>Reports that the requested fiscal resource is unavailable.</summary>
    private static IResult Missing() => Error(404,"fiscal_not_found");
    /// <summary>Restricts fiscal queries to the selected establishment.</summary>
    private IQueryable<T> Rows<T>(Guid store) where T : EstablishmentRow =>
        db.Set<T>().Where(x => x.TenantId == Tenant && x.CompanyId == CompanyId && x.StoreId == store);

    /// <summary>Checks establishment access and the required fiscal permission.</summary>
    private async Task<IResult?> Check(Guid store, string permission)
    {
        if (!can("fiscal." + permission)) return Error(403,"forbidden");
        if (!await stores.AnyAsync(x => x.Id == store,Ct)) return Missing();
        if (permission != "read")
        {
            var scope = $"fiscal:{Tenant}:{CompanyId}:{store}";
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({scope},0))",Ct);
        }
        return null;
    }

    /// <summary>Projects issuer details without exposing signing material.</summary>
    private static object View(Issuer x) => new { x.StoreId, x.Cnpj, x.State, x.Municipality, x.Regime,
        x.StateRegistration, x.MunicipalRegistration, x.ServiceProvider, x.Revision };
    /// <summary>Projects the series environment, terminal assignment and numbering position.</summary>
    private static object View(NumberSeries x) => new { x.Id, x.Environment, x.Model, x.Series, x.TerminalId, x.LastNumber };

    /// <summary>Reads fiscal configuration for the current establishment.</summary>
    internal async Task<IResult> Profile(Guid store)
    {
        if (await Check(store,"read") is { } error) return error;
        if (await Rows<Issuer>(store).SingleOrDefaultAsync(Ct) is not { } issuer) return Missing();
        var certificate = await Rows<SigningCredential>(store)
            .Select(x => new { x.Fingerprint, x.ValidFrom, x.ValidUntil }).SingleOrDefaultAsync(Ct);
        var series = await Rows<NumberSeries>(store).OrderBy(x => x.Model).ThenBy(x => x.Series).ToArrayAsync(Ct);
        return Results.Ok(new { issuer = View(issuer), certificate, series = series.Select(View).ToArray() });
    }

    /// <summary>Validates issuer changes before updating the fiscal profile.</summary>
    internal async Task<IResult> Update(Guid store, ProfileInput input)
    {
        if (await Check(store,"manage") is { } error) return error;
        var doc = input.Cnpj?.Trim().ToUpperInvariant() ?? "";
        if (company.Document.Length != 14 || !Cnpj.IsValid(doc) || doc[..8] != company.Document[..8] ||
            !Cnpj.States.Contains(input.State) || input.Municipality is not { Length: 7 } ||
            !input.Municipality.All(char.IsAsciiDigit) || input.Regime is not ("mei" or "simples_nacional") ||
            input.StateRegistration?.Length > 32 || input.MunicipalRegistration?.Length > 32 ||
            input.ServiceProvider is not (null or "national"))
            return Error(422,"invalid_issuer");
        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (input.Revision != (issuer?.Revision ?? 0)) return Error(409,"stale_issuer");
        if (issuer == null)
        {
            issuer = new Issuer { TenantId = Tenant, CompanyId = CompanyId, StoreId = store, Cnpj = doc };
            db.Add(issuer);
        }
        if (issuer.Cnpj != doc) return Error(409,"issuer_locked");
        issuer.State = input.State;
        issuer.Municipality = input.Municipality;
        issuer.Regime = input.Regime;
        issuer.StateRegistration = input.StateRegistration?.Trim();
        issuer.MunicipalRegistration = input.MunicipalRegistration?.Trim();
        issuer.ServiceProvider = input.ServiceProvider;
        issuer.Revision++;
        return Results.Ok(View(issuer));
    }

    /// <summary>Creates a numbering series for the specified model and environment.</summary>
    internal async Task<IResult> AddSeries(Guid store, SeriesInput input)
    {
        if (await Check(store,"manage") is { } error) return error;
        if (input.Environment != "homologation" || input.Model is not (55 or 65) || input.Series is < 1 or > 889 ||
            input.TerminalId is Guid terminal && (input.Model != 65 || !Ids.IsV7(terminal)))
            return Error(422,"invalid_series");
        if (!await Rows<Issuer>(store).AnyAsync(Ct)) return Missing();
        var series = new NumberSeries { TenantId = Tenant, CompanyId = CompanyId, StoreId = store,
            Environment = input.Environment, Model = input.Model, Series = input.Series, TerminalId = input.TerminalId };
        db.Add(series);
        return Results.Json(View(series),statusCode:201);
    }

    /// <summary>Allocates a fiscal number under the series reservation rules.</summary>
    internal async Task<IResult> Reserve(Guid store, Guid id, ReserveInput input)
    {
        if (await Check(store,"issue") is { } error) return error;
        if (!Ids.IsV7(input.DocumentId)) return Error(422,"invalid_document_id");
        var series = await Rows<NumberSeries>(store).SingleOrDefaultAsync(x => x.Id == id,Ct);
        if (series == null) return Missing();
        if (series.TerminalId.HasValue) return Error(409,"terminal_owned_series");
        var ticket = await Rows<NumberReservation>(store).SingleOrDefaultAsync(x => x.DocumentId == input.DocumentId,Ct);
        var created = ticket == null;
        if (created && await Rows<LocalDocument>(store).AnyAsync(x => x.Id == input.DocumentId,Ct)) return Error(409,"document_conflict");
        if (ticket == null)
        {
            if (series.Reserve() is not int number) return Error(409,"series_exhausted");
            ticket = new NumberReservation { TenantId = Tenant, CompanyId = CompanyId, StoreId = store, SeriesId = id,
                DocumentId = input.DocumentId, Number = number,
                IssuerRevision = await Rows<Issuer>(store).Select(x => x.Revision).SingleAsync(Ct) };
            db.Add(ticket);
        }
        if (ticket.SeriesId != id) return Error(409,"document_already_reserved");
        if (!created && await BlockedNumber(store,ticket)) return Error(409,"number_blocked");
        return Results.Json(new { ticket.DocumentId, ticket.SeriesId, ticket.Number, ticket.ReservedAt,
            ticket.IssuerRevision, series.Model, series.Series, series.Environment },statusCode:created ? 201 : 200);
    }
}
