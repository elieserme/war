using System.Globalization;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record IssuerInput(string? Cnpj, string? State, string? Municipality, string? Regime,
    int? Revision, string? StateRegistration, string? MunicipalRegistration, string? ServiceProvider);

public sealed record IssuerView(Guid StoreId, string Cnpj, string State, string Municipality, string Regime,
    int Revision, string? StateRegistration, string? MunicipalRegistration, string? ServiceProvider);

public sealed record EstablishmentView(IssuerView Issuer, StoreCertificateView? Certificate, FiscalSeriesView[] Series);

internal static class EstablishmentProfile
{
    internal static void Map(RouteGroupBuilder group)
    {
        const string path = "/establishments/{storeId:guid}";
        group.MapGet(path + "/tax/rules", FiscalTaxRules.ListAsync)
            .WithSummary("List store tax rule versions").Produces<TaxRuleView[]>();
        group.MapPost(path + "/tax/rules", FiscalTaxRules.PublishAsync)
            .WithSummary("Publish a store tax rule version").Produces<TaxRuleView>(201);
        group.MapGet(path + "/homologation/dispatches/{id:guid}", ReadNfceDispatch.ReadAsync)
            .WithSummary("Read the local status of an SP NFC-e dispatch").Produces<NfceDispatch>();
        group.MapPost(path + "/homologation/dispatches/{id:guid}", QueueNfce.EnqueueAsync)
            .WithSummary("Queue an SP NFC-e for homologation").Produces<NfceDispatch>(202).Produces<NfceDispatch>();
        group.MapGet(path + "/homologation/dispatches/{id:guid}/receipt", ReadNfceReceipt.ReadAsync)
            .WithSummary("Read the signed receipt for an authorized SP NFC-e").Produces<NfceReceipt>();
        group.MapPost(path + "/simulation/documents/{id:guid}/events", SignNfce.SignAsync)
            .WithSummary("Sign a local SP NFC-e in homologation").Produces<SimulationDocument>();
        group.MapPost(path + "/simulation/documents", RequestNfce.CreateAsync)
            .WithSummary("Reserve a central SP NFC-e number and capture the local document in homologation")
            .Produces<SimulationDocument>(201).Produces<SimulationDocument>();
        group.MapGet(path + "/simulation/documents", SimulationDocuments.ListAsync)
            .WithSummary("List the latest local fiscal documents for a store").Produces<SimulationDocument[]>();
        group.MapGet(path + "/simulation/documents/{id:guid}/xml", SimulationDocuments.XmlAsync)
            .WithSummary("Download the signed local fiscal XML").Produces<byte[]>(200, "application/xml");
        group.MapGet(path + "/homologation/nfce/issues", NfceIssues.ReadAsync)
            .WithSummary("List SP NFC-e homologation issues for a store").Produces<NfceIssuePage>();
        group.MapPost(path + "/homologation/nfce/contingencies", NfceContingency.AcceptAsync)
            .WithSummary("Validate and archive a signed SP NFC-e contingency in homologation")
            .Produces<ContingencyReceipt>(201).Produces<ContingencyReceipt>();
        group.MapPost(path + "/homologation/nfce/catalog", TerminalCatalog.ReadAsync)
            .WithSummary("Prepare a batch of SP NFC-e products for homologation").Produces<TerminalCatalogView>();
        group.MapPost(path + "/series", FiscalSeries.CreateAsync)
            .WithSummary("Create a homologation series").Produces<FiscalSeriesView>(201);
        group.MapGet(path + "/series/{id:guid}/gaps", SeriesGaps.ReadAsync)
            .WithSummary("List unaccounted numbers in a homologation NFC-e series").Produces<SeriesGapPage>();
        group.MapGet(path + "/series/{id:guid}/offline-profile", FiscalSeries.OfflineAsync)
            .WithSummary("Read the active terminal's offline NFC-e profile").Produces<OfflineProfileView>();
        group.MapPut(path + "/certificate", StoreCertificate.ImportAsync)
            .WithSummary("Import or replace the store A1 signing certificate").Produces<StoreCertificateView>();
        group.MapGet(path, ReadAsync).WithSummary("Read the fiscal profile of a store").Produces<EstablishmentView>();
        group.MapPut(path, SaveAsync).WithSummary("Save a store issuer at the expected revision").Produces<IssuerView>();
    }

    private static async Task<IResult> ReadAsync(Guid storeId, HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        var profile = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select i.cnpj, i.state, i.municipality, i.regime, i.revision,
                       i.state_registration, i.municipal_registration, i.service_provider,
                       c.fingerprint, c.valid_from, c.valid_until,
                       f.id, f.environment, f.model, f.series, f.terminal_id, f.last_number
                from fiscal_issuer i
                join store s on (s.tenant_id,s.company_uuid,s.id) = (i.tenant_id,i.company_uuid,i.id)
                left join store_certificate c on (c.tenant_id,c.company_uuid,c.id) = (i.tenant_id,i.company_uuid,i.id)
                    and c.deleted_at is null
                left join fiscal_series f on (f.tenant_id,f.company_uuid,f.store_id) = (i.tenant_id,i.company_uuid,i.id)
                    and f.deleted_at is null
                where i.tenant_id = $1 and i.company_uuid = $2 and i.id = $3
                    and i.deleted_at is null and s.deleted_at is null
                order by f.model, f.series
                """, conn);
            BindStore(cmd, caller, storeId);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token)) throw ProblemException.NotFound();
            var issuer = new IssuerView(storeId, r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetInt32(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6),
                r.IsDBNull(7) ? null : r.GetString(7));
            var certificate = r.IsDBNull(8) ? null : new StoreCertificateView(r.GetString(8),
                r.GetFieldValue<DateTimeOffset>(9), r.GetFieldValue<DateTimeOffset>(10));
            var series = new List<FiscalSeriesView>();
            do
            {
                if (!r.IsDBNull(11))
                    series.Add(new(r.GetGuid(11), r.GetString(12), r.GetInt32(13), r.GetInt32(14),
                        r.IsDBNull(15) ? null : r.GetGuid(15), r.GetInt32(16)));
            } while (await r.ReadAsync(token));
            return new EstablishmentView(issuer, certificate, [.. series]);
        }, ct);
        return TypedResults.Ok(profile);
    }

    private static async Task<IResult> SaveAsync(Guid storeId, IssuerInput input, HttpContext ctx, DbSession db,
        AppSettings settings, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        caller.RequireStoreAccess(storeId);
        ctx.Response.Headers.CacheControl = "no-store";
        await using var tx = await db.BeginWriteAsync(caller, ct);
        // Lock the parent even for the first write, when there is no issuer row to lock.
        await using var check = tx.CreateCommand("""
            select s.cnpj, i.cnpj, i.revision from store s
            left join fiscal_issuer i on (i.tenant_id,i.company_uuid,i.id) = (s.tenant_id,s.company_uuid,s.id)
                and i.deleted_at is null
            where s.tenant_id = $1 and s.company_uuid = $2 and s.id = $3 and s.deleted_at is null
            for update of s
            """);
        BindStore(check, caller, storeId);
        IssuerView issuer;
        await using (var r = await check.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw ProblemException.NotFound();
            issuer = Validate(input, caller.CompanyId, storeId);
            if (input.Revision != (r.IsDBNull(2) ? 0 : r.GetInt32(2))) throw Stale();
            if (!r.IsDBNull(1) && r.GetString(1) != issuer.Cnpj)
                throw ProblemException.Conflict("issuer_locked", "O CNPJ do emitente não pode ser alterado.");
            if (!r.IsDBNull(0) && r.GetString(0) != issuer.Cnpj)
                throw InvalidIssuer();
        }

        var create = input.Revision == 0;
        await using var cmd = tx.CreateCommand(create ? """
            insert into fiscal_issuer (tenant_id, company_uuid, id, cnpj, state, municipality, regime, revision,
                state_registration, municipal_registration, service_provider, sync_generation)
            values ($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12)
            on conflict (tenant_id,company_uuid,id) do nothing
            """ : """
            update fiscal_issuer set state = $5, municipality = $6, regime = $7, revision = $8,
                state_registration = $9, municipal_registration = $10, service_provider = $11
            where tenant_id = $1 and company_uuid = $2 and id = $3 and cnpj = $4
                and revision = $8 - 1 and deleted_at is null
            """);
        BindStore(cmd, caller, storeId);
        cmd.Parameters.AddWithValue(issuer.Cnpj);
        cmd.Parameters.AddWithValue(issuer.State);
        cmd.Parameters.AddWithValue(issuer.Municipality);
        cmd.Parameters.AddWithValue(issuer.Regime);
        cmd.Parameters.AddWithValue(issuer.Revision);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)issuer.StateRegistration ?? DBNull.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)issuer.MunicipalRegistration ?? DBNull.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)issuer.ServiceProvider ?? DBNull.Value);
        if (create) cmd.Parameters.AddWithValue(settings.SyncGeneration);
        if (await cmd.ExecuteNonQueryAsync(ct) != 1) throw Stale();
        await tx.AuditAsync("FiscalIssuer", storeId, create ? AuditRevType.Create : AuditRevType.Update,
            JsonSerializer.Serialize(issuer, AppJsonContext.Default.IssuerView), ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(issuer);
    }

    internal static void BindStore(NpgsqlCommand cmd, CallerContext caller, Guid storeId)
    {
        cmd.Parameters.AddWithValue(caller.TenantId);
        cmd.Parameters.AddWithValue(caller.CompanyUuid);
        cmd.Parameters.AddWithValue(storeId);
    }

    private static IssuerView Validate(IssuerInput input, string company, Guid storeId)
    {
        var cnpj = input.Cnpj?.Trim().ToUpperInvariant();
        if (cnpj is not { Length: 14 } || !DocumentValidator.IsValidCnpj(cnpj) || cnpj[..8] != company[..8] ||
            input.State is not { Length: 2 } state || state != state.ToUpperInvariant() ||
            LocalNfseService.TryUfCode(state) is not int code ||
            input.Municipality is not { Length: 7 } city || !city.All(char.IsAsciiDigit) ||
            !city.StartsWith(code.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) ||
            input.Regime is not ("mei" or "simples_nacional") || input.ServiceProvider is not (null or "national") ||
            input.Revision is null or < 0 or int.MaxValue ||
            input.StateRegistration?.Length > 32 || input.MunicipalRegistration?.Length > 32)
            throw InvalidIssuer();
        return new IssuerView(storeId, cnpj, state, city, input.Regime, input.Revision.Value + 1,
            input.StateRegistration?.Trim(), input.MunicipalRegistration?.Trim(), input.ServiceProvider);
    }

    private static ProblemException InvalidIssuer() =>
        new(422, "invalid_issuer", "Emitente inválido", "Confira o CNPJ da loja, UF, município, regime e inscrições.");

    private static ProblemException Stale() =>
        ProblemException.Conflict("stale_issuer", "Recarregue a configuração antes de salvar.");
}
