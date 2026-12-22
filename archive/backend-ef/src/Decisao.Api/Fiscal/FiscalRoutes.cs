using Decisao.Infrastructure.References;
using Decisao.Api.Auth;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal static class FiscalRoutes
{
    /// <summary>Maps issuer, numbering, document and tax operations.</summary>
    internal static void MapFiscal(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/fiscal/establishments/{storeId:guid}");
        group.MapPost("/homologation/nfce/catalog", (Guid storeId,Guid[] ids,AuthFlow f) => f.Fiscal.Documents.TerminalCatalog(storeId,ids));
        group.MapGet("/series/{id:guid}/offline-profile", (Guid storeId,Guid id,AuthFlow f) =>
            f.Fiscal.Documents.OfflineProfileFor(storeId,id));
        group.MapPost("/homologation/nfce/contingencies", (Guid storeId,Decisao.Nfce.OfflineNote note,AuthFlow f) =>
            f.Fiscal.Documents.AcceptOffline(storeId,note));
        group.MapGet("/homologation/nfce/issues", (Guid storeId, Guid? after, AuthFlow f) =>
            f.Fiscal.Documents.RetailIssues(storeId,after));
        group.MapGet("/alert-history",(Guid storeId,Guid? before,string? filter,AuthFlow f) =>
            f.Fiscal.Monitoring.AlertHistory(storeId,before,filter));
        group.MapPost("/alert-history/{id:guid}/retry",(Guid storeId,Guid id,RecheckInput input,AuthFlow f) =>
            f.Fiscal.Monitoring.RetryAlert(storeId,id,input));
        group.MapGet("/alert-settings/expiry-options", (Guid storeId,string? term,AuthFlow f) =>
            f.Fiscal.Monitoring.ExpiryOptions(storeId,term));
        group.MapGet("/alert-settings", (Guid storeId,AuthFlow f) => f.Fiscal.Monitoring.AlertSettings(storeId));
        group.MapPut("/alert-settings", (Guid storeId,FiscalPreferences input,AuthFlow f) => f.Fiscal.Monitoring.AlertSettings(storeId,input));
        group.MapGet("/indicators", (Guid storeId,DateOnly from,DateOnly to,string? model,AuthFlow f) =>
            f.Fiscal.Monitoring.Indicators(storeId,from,to,model));
        group.MapGet("/monitor", (Guid storeId,string? model,string? filter,Guid? before,AuthFlow f) =>
            f.Fiscal.Monitoring.Monitor(storeId,model,filter,before));
        var nfse = group.MapGroup("/homologation/nfse/{id:guid}");
        nfse.MapPost("", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"send"));
        nfse.MapGet("", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"status"));
        nfse.MapGet("/mail", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.FiscalMailHistory(storeId,id));
        nfse.MapPost("/mail", (Guid storeId,Guid id,FiscalMailInput input,AuthFlow f) => f.Fiscal.Sefin.FiscalMailHistory(storeId,id,input));
        nfse.MapGet("/danfse.pdf", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"pdf"));
        nfse.MapGet("/original/danfse.pdf", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"original-pdf"));
        nfse.MapGet("/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"xml"));
        nfse.MapPost("/replacement", (Guid storeId,Guid id,ReplaceInput input,AuthFlow f) =>
            f.Fiscal.Sefin.ReplaceService(storeId,id,input));
        nfse.MapGet("/original/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"original"));
        nfse.MapGet("/original-dps/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"original-dps"));
        nfse.MapGet("/replacement/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"replacement"));
        nfse.MapPost("/cancellation", (Guid storeId,Guid id,NationalCancel input,AuthFlow f) =>
            f.Fiscal.Sefin.Sefin(storeId,id,"cancel",cancel:input));
        nfse.MapGet("/cancellation/xml", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"event"));
        nfse.MapPost("/recheck", (Guid storeId,Guid id,RecheckInput input,AuthFlow f) => f.Fiscal.Sefin.Sefin(storeId,id,"recheck",input));
        var jobs = group.MapGroup("/homologation/dispatches/{id:guid}");
        jobs.MapPost("", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Documents.Dispatch(storeId,id,true));
        jobs.MapGet("", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Documents.Dispatch(storeId,id,false));
        jobs.MapPost("/cancellation", (Guid storeId,Guid id,CancelInput input,AuthFlow f) =>
            f.Fiscal.Documents.CancelRetail(storeId,id,input));
        jobs.MapGet("/cancellation", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Documents.Cancellation(storeId,id));
        jobs.MapPost("/recheck", (Guid storeId, Guid id, RecheckInput input, AuthFlow f) =>
            f.Fiscal.Documents.Recheck(storeId,id,input));
        jobs.MapGet("/receipt", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Documents.RetailReceipt(storeId,id));
        jobs.MapGet("/processed", (Guid storeId,Guid id,AuthFlow f) => f.Fiscal.Documents.Processed(storeId,id));
        jobs.MapPost("/invoice-events", (Guid storeId,Guid id,InvoiceEventInput input,AuthFlow f) =>
            f.Fiscal.Documents.InvoiceEvent(storeId,id,input));
        jobs.MapGet("/protocol", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Documents.Dispatch(storeId,id,false,true));
        var returns = group.MapGroup("/simulation/returns");
        returns.MapPost("", (Guid storeId, ReturnInput input, AuthFlow f) => f.Fiscal.Documents.IssueReturn(storeId,input));
        returns.MapGet("/{id:guid}", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Documents.ReadReturn(storeId,id,false));
        returns.MapGet("/{id:guid}/xml", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Documents.ReadReturn(storeId,id,true));
        var docs = group.MapGroup("/simulation/documents");
        docs.MapPost("", (Guid storeId, DocumentInput input, AuthFlow f) => f.Fiscal.Documents.RequestDocument(storeId,input));
        docs.MapGet("", (Guid storeId, string? status, AuthFlow f) => f.Fiscal.Documents.Documents(storeId,status));
        docs.MapGet("/{id:guid}", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Documents.Document(storeId,id));
        docs.MapGet("/{id:guid}/xml", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Documents.Document(storeId,id,true));
        docs.MapPost("/{id:guid}/dps", (Guid storeId, Guid id, DpsInput input, AuthFlow f) =>
            f.Fiscal.Sefin.SignDps(storeId,id,input));
        docs.MapPost("/{id:guid}/events", (Guid storeId, Guid id, StepInput input, AuthFlow f) => f.Fiscal.Simulation.Advance(storeId,id,input));
        group.MapGet("/tax/sales/{saleId:guid}", (Guid storeId, Guid saleId, AuthFlow f) => f.Fiscal.Documents.SaleHistory(storeId,saleId));
        group.MapPost("/tax/sales/{saleId:guid}/preview", (Guid storeId, Guid saleId, SaleTaxInput input, AuthFlow f) =>
            f.Fiscal.Documents.PreviewSale(storeId,saleId,input)).WithMetadata(new AllowedDuringBillingHold());
        group.MapPost("/tax/rules", (Guid storeId, TaxPolicy input, int? expectedVersion, AuthFlow f) =>
            f.Fiscal.Tax.Publish(storeId,input,expectedVersion));
        group.MapGet("/tax/rules", (Guid storeId, AuthFlow f) => f.Fiscal.Tax.Rules(storeId));
        group.MapPost("/tax/references/preview", (Guid storeId, string kind, AuthFlow f) =>
            f.Fiscal.References.PreviewReferences(storeId,kind)).WithMetadata(new AllowedDuringBillingHold());
        group.MapGet("/tax/references/history", (Guid storeId, AuthFlow f) => f.Fiscal.References.ReferenceLog(storeId));
        group.MapGet("/tax/references", (Guid storeId, AuthFlow f) => f.Fiscal.References.GetReferences(storeId));
        group.MapPost("/tax/references", (Guid storeId, ReferenceCatalog input, AuthFlow f) =>
            f.Fiscal.References.SaveReferences(storeId,input));
        group.MapPost("/tax/coverage/excel/export", (Guid storeId, Guid[] ids, AuthFlow f) =>
            f.Fiscal.References.ExportClassifications(storeId,ids)).WithMetadata(new AllowedDuringBillingHold());
        group.MapPost("/tax/coverage/excel/preview", (Guid storeId, AuthFlow f) =>
            f.Fiscal.References.PreviewClassifications(storeId)).WithMetadata(new AllowedDuringBillingHold());
        group.MapPost("/tax/coverage/classifications", (Guid storeId, ClassificationChange[] input, AuthFlow f) =>
            f.Fiscal.References.CorrectClassifications(storeId,input));
        group.MapPost("/tax/coverage/{id:guid}/classification", (Guid storeId, Guid id, ClassificationFix input, AuthFlow f) =>
            f.Fiscal.References.CorrectClassification(storeId,id,input));
        group.MapPost("/tax/coverage/{id:guid}/rules", (Guid storeId, Guid id, AssistedRule input, AuthFlow f) =>
            f.Fiscal.References.PublishFromCoverage(storeId,id,input));
        group.MapGet("/tax/coverage/history", (Guid storeId, DateOnly? from, DateOnly? to, bool? excel, AuthFlow f) =>
            f.Fiscal.References.ComplianceLog(storeId,from,to,excel == true));
        group.MapGet("/tax/coverage", (Guid storeId, DateOnly from, DateOnly to, string destination,
            string recipient, string? status, string? q, int? page, AuthFlow f) =>
            f.Fiscal.References.Coverage(storeId,from,to,destination,recipient,status,q,page ?? 0));
        group.MapPost("/tax/batch", (Guid storeId, BatchInput input, string? format, string? revision, AuthFlow f) =>
            f.Fiscal.Tax.Batch(storeId,input,format,revision));
        group.MapPost("/tax/compare", (Guid storeId, DateOnly compareTo, Assessment input, AuthFlow f) =>
            f.Fiscal.Tax.CompareTax(storeId,input,compareTo));
        group.MapPost("/tax/simulate", (Guid storeId, Assessment input, AuthFlow f) => f.Fiscal.Tax.Calculate(storeId,input,false)).WithMetadata(new AllowedDuringBillingHold());
        group.MapPost("/tax/calculations", (Guid storeId, Assessment input, AuthFlow f) => f.Fiscal.Tax.Calculate(storeId,input,true));
        group.MapGet("/tax/calculations", (Guid storeId, string? q, string? tax, DateOnly? from, DateOnly? to,
            int? page, AuthFlow f) => f.Fiscal.Tax.Calculations(storeId,q,tax,from,to,page ?? 0));
        group.MapGet("/tax/calculations/{id:guid}/export", (Guid storeId, Guid id, string format, AuthFlow f) =>
            f.Fiscal.Tax.ExportCalculation(storeId,id,format));
        group.MapGet("/tax/calculations/{id:guid}/compare/{other:guid}", (Guid storeId, Guid id, Guid other, AuthFlow f) =>
            f.Fiscal.Tax.CompareStored(storeId,id,other));
        group.MapGet("/tax/calculations/{id:guid}", (Guid storeId, Guid id, AuthFlow f) => f.Fiscal.Tax.History(storeId,id));
        group.MapGet("", (Guid storeId, AuthFlow f) => f.Fiscal.Configuration.Profile(storeId));
        group.MapPut("", (Guid storeId, ProfileInput input, AuthFlow f) => f.Fiscal.Configuration.Update(storeId,input));
        group.MapPut("/certificate", (Guid storeId, AuthFlow f) => f.Fiscal.Configuration.Import(storeId));
        group.MapPost("/series", (Guid storeId, SeriesInput input, AuthFlow f) => f.Fiscal.Configuration.AddSeries(storeId,input));
        var numbers = group.MapGroup("/series/{id:guid}");
        numbers.MapGet("/gaps",(Guid storeId,Guid id,int? after,AuthFlow f) => f.Fiscal.Configuration.Gaps(storeId,id,after ?? 0));
        numbers.MapPost("/invalidations",(Guid storeId,Guid id,InvalidationInput input,AuthFlow f) =>
            f.Fiscal.Configuration.Invalidate(storeId,id,input));
        numbers.MapGet("/invalidations/{requestId:guid}",(Guid storeId,Guid id,Guid requestId,AuthFlow f) =>
            f.Fiscal.Configuration.Invalidation(storeId,id,requestId));
        group.MapPost("/series/{id:guid}/reservations", (Guid storeId, Guid id, ReserveInput input, AuthFlow f) =>
            f.Fiscal.Configuration.Reserve(storeId,id,input));
    }
}
