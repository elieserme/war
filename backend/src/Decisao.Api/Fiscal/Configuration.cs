using Decisao.Infrastructure.References;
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

internal sealed partial class FiscalConfigurationService(FiscalContext context) : FiscalDocumentOperations(context)
{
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
