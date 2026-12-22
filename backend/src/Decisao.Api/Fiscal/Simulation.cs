using static Decisao.Domain.Fiscal.FiscalCertificate;
using Decisao.Nfce;
using System.Xml.Schema;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Text;
using System.Text.Json;
using System.Xml;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalSimulationService(FiscalContext context) : FiscalDocumentOperations(context)
{
    /// <summary>Validates and records the next step of the local fiscal simulation.</summary>
    internal async Task<IResult> Advance(Guid store, Guid id, StepInput input)
    {
        if (await Check(store,input.Action is "cancel" or "abandon" ? "manage" : "issue") is { } error) return error;
        if (!Ids.IsV7(input.Id) || input.Reason?.Length > 500) return Error(422,"invalid_event");
        if (await Rows<LocalDocument>(store).SingleOrDefaultAsync(x => x.Id == id,Ct) is not { } doc) return Missing();
        var request = JsonSerializer.Serialize(input,Wire);
        var prior = await Rows<DocumentEvent>(store).SingleOrDefaultAsync(x => x.Id == input.Id,Ct);
        if (prior != null) return prior.DocumentId == id && prior.ActorId == db.Scope.ActorId && prior.Request == request
            ? Results.Ok(Summary(doc)) : Error(409,"event_conflict");
        if (input.Action is "sign" or "submit" or "lose_response" or "reject")
        {
            await CommercialLock();
            if (!await Sources(store).AnyAsync(x => x.Id == doc.SaleId && x.Status == "completed" && x.ReturnedAmount == 0,Ct))
                return Error(409,"source_changed");
        }
        if (doc.Status is "queued" or "uncertain" or "authorized" &&
            (doc.SignedXml == null || doc.Digest != Digest(doc.SignedXml))) return Error(409,"archive_mismatch");
        // This local test double always accepts before losing the response. Lookup never submits again.
        switch (doc.Status,input.Action)
        {
            case ("requested","sign"):
                if (await Sign(doc) is { } failure) return failure;
                doc.Status = JsonSerializer.Deserialize<DocumentInput>(doc.Request,Wire)!.Nfe == null ? "queued" : "validated";
                break;
            case ("queued","lose_response"):
                doc.Status = "uncertain";
                break;
            case ("queued","submit") or ("uncertain","lookup"):
                doc.Protocol = "SIM-" + doc.Digest;
                doc.Status = "authorized";
                break;
            case ("queued","reject"):
            case ("authorized","cancel"):
            case ("requested" or "queued" or "validated","abandon"):
                if (doc.Status == "validated" && await Rows<FiscalDispatch>(store).AnyAsync(x => x.DocumentId == id,Ct))
                    return Error(409,"document_dispatched");
                if (doc.Status == "validated" && await Rows<FiscalReturn>(store).AnyAsync(x => x.OriginalId == id,Ct))
                    return Error(409,"document_referenced");
                if (string.IsNullOrWhiteSpace(input.Reason)) return Error(422,"reason_required");
                doc.Status = input.Action switch { "reject" => "rejected","cancel" => "cancelled",_ => "abandoned" };
                break;
            default: return Error(409,"invalid_document_transition");
        }
        Record(doc,input.Id,input.Action,request,input.Reason);
        return Results.Ok(Summary(doc));
    }
}
