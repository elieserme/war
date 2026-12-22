using Decisao.Nfce;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed partial class FiscalDocumentsService
{
    // Standalone desktop terminals can have a series without a mobile sync registration.
    /// <summary>Rejects submissions from a terminal outside its active registration.</summary>
    private async Task<IResult?> CheckRegisteredTerminal(Guid terminal)
    {
        var device = await db.Set<SyncDevice>().SingleOrDefaultAsync(x =>
            x.TenantId == Tenant && x.CompanyId == CompanyId && x.Id == terminal,Ct);
        if (device == null) return null;
        if (device.UserId != db.Scope.ActorId) return Error(409,"device_conflict");
        return device.RevokedAt == null ? null : Error(401,"device_revoked");
    }

    /// <summary>Builds the terminal profile from its assigned series and issuer revision.</summary>
    internal async Task<IResult> OfflineProfileFor(Guid store,Guid id)
    {
        if (await Check(store,"read") is { } error) return error;
        if (!can("fiscal.issue") || !can("sales.offline")) return Error(403,"forbidden");
        var series = await Rows<NumberSeries>(store).SingleOrDefaultAsync(x => x.Id == id,Ct);
        var issuer = await Rows<Issuer>(store).SingleOrDefaultAsync(Ct);
        if (issuer == null || series == null) return Missing();
        if (issuer.State != "SP" || string.IsNullOrWhiteSpace(issuer.StateRegistration) ||
            series is not { Model:65,Environment:"homologation",TerminalId:Guid terminal })
            return Error(422,"invalid_offline_series");
        if (await CheckRegisteredTerminal(terminal) is { } denied) return denied;
        var cert = await Rows<SigningCredential>(store).SingleOrDefaultAsync(Ct);
        var checkedAt = UtcNow;
        if (cert == null || cert.ValidFrom > checkedAt || cert.ValidUntil <= checkedAt)
            return Error(409,"certificate_required");
        return Results.Ok(new OfflineProfile(store,id,terminal,series.Series,series.LastNumber,issuer.Cnpj,
            company.LegalName,issuer.Regime,issuer.StateRegistration,issuer.Municipality,issuer.Revision,cert.Fingerprint));
    }

    /// <summary>Checks a signed contingency submission against the original sale and terminal.</summary>
    internal Task<IResult> AcceptOffline(Guid store,OfflineNote note)
    {
        if (!can("sales.offline")) return Task.FromResult(Error(403,"forbidden"));
        if (!Ids.IsV7(note.Id) || !Ids.IsV7(note.SaleId) || !Ids.IsV7(note.SeriesId) || !Ids.IsV7(note.TerminalId) ||
            note.Number is < 1 or > 999999999 || note.NumericCode is not { Length:8 } ||
            !note.NumericCode.All(char.IsAsciiDigit) || int.Parse(note.NumericCode) == note.Number ||
            note.Contingency == null || !note.Contingency.Valid(note.IssuedAt) || note.IssuerAddress == null ||
            note.SignedXml is not { Length: > 0 and <= 1000000 } || note.IssuedAt > UtcInstant.AddMinutes(5) ||
            note.IssuedAt.Offset != TimeSpan.FromHours(-3))
            return Task.FromResult(Error(422,"invalid_contingency"));
        return RequestDocument(store,new DocumentInput(note.Id,"65","SP","consumer",note.SaleId,
            SeriesId:note.SeriesId,Nfe:new Layout(note.IssuerAddress,Payments:note.Payments)),note);
    }

    /// <summary>Archives the terminal's signed XML for replay and later submission.</summary>
    private async Task<IResult?> ArchiveOffline(LocalDocument doc,OfflineNote note,string cnpj)
    {
        var credential = await Rows<SigningCredential>(doc.StoreId).SingleOrDefaultAsync(Ct);
        if (credential == null || credential.ValidFrom > doc.CreatedAt || credential.ValidUntil <= doc.CreatedAt)
            return Error(409,"certificate_mismatch");
        // The pinned writer and PKCS#1 v1.5 produce deterministic bytes. Reproduce only from trusted
        // commercial and fiscal data. Never parse an untrusted signature or accept a different archive.
        if (await Sign(doc) is { } failure) return failure;
        if (doc.SignedXml != note.SignedXml || doc.Digest != note.Digest ||
            SefazXml.Inspect(note.SignedXml,note.Digest,cnpj) is not { } key)
            return Error(409,"offline_archive_mismatch");
        doc.SignedXml = note.SignedXml;
        doc.Status = "validated";
        db.Add(new FiscalDispatch { TenantId = Tenant,CompanyId = CompanyId,StoreId = doc.StoreId,DocumentId = doc.Id,
            AccessKey = key,Authorizer = "SP65",IsReturn = false,Digest = note.Digest });
        return null;
    }
}
