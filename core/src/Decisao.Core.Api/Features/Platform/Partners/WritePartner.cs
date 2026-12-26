using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    private static async Task<IResult> CreatePartnerAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var input = ParseAndValidatePartner(body);
        var id = Guid.CreateVersion7();

        var created = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var code = input.ReferralCode is null
                ? await GenerateReferralCodeAsync(conn, tx, input.Name, tok)
                : await EnsureReferralFreeAsync(conn, tx, input.ReferralCode, id, tok);

            var ins = conn.Sql("""
                insert into platform_partner (
                    id, kind, name, document, email, phone, referral_code,
                    commission_percent, commission_months, pix_key, status, notes, created_at, created_by)
                values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14)
                """, tx);
            await ins.ExecuteAsync([
                id,
                input.Kind,
                input.Name,
                input.Document,
                input.Email,
                input.Phone,
                code,
                input.CommissionPercent,
                input.CommissionMonths.HasValue ? (object)input.CommissionMonths.Value : DBNull.Value,
                input.PixKey,
                input.Status,
                input.Notes,
                now,
                caller.AccountId
            ], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "partner.created", "partner", id.ToString(), BuildPartnerAudit(input, code), now, tok);
            return await LoadPartnerViewAsync(conn, id, tok, tx);
        }, ct);

        ctx.Response.Headers.Location = PlatformShared.OriginBase(ctx) + "/v1/platform/partners/" + id;
        return PlatformShared.JsonCreated(created);
    }

    private static async Task<IResult> UpdatePartnerAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await PlatformShared.RequireOperatorAsync(ctx, db, ct);
        var body = await PlatformShared.ReadJsonObjectAsync(ctx, ct);
        var input = ParseAndValidatePartner(body);

        var updated = await db.WriteGlobalAsync(async (conn, tx, tok) =>
        {
            var now = DateTimeOffset.UtcNow;
            var sel = conn.Sql("select referral_code from platform_partner where id = $1 for update", tx);
            var existingCode = await sel.ExecuteScalarAsync([id], tok) as string;
            if (existingCode is null)
                throw ProblemException.NotFound("Parceiro não encontrado.");

            var code = input.ReferralCode is null
                ? existingCode
                : await EnsureReferralFreeAsync(conn, tx, input.ReferralCode, id, tok);

            var upd = conn.Sql("""
                update platform_partner
                set kind = $1, name = $2, document = $3, email = $4, phone = $5, referral_code = $6,
                    commission_percent = $7, commission_months = $8, pix_key = $9, status = $10, notes = $11, updated_at = $12
                where id = $13
                """, tx);
            await upd.ExecuteAsync([
                input.Kind,
                input.Name,
                input.Document,
                input.Email,
                input.Phone,
                code,
                input.CommissionPercent,
                input.CommissionMonths.HasValue ? (object)input.CommissionMonths.Value : DBNull.Value,
                input.PixKey,
                input.Status,
                input.Notes,
                now,
                id
            ], tok);

            await PlatformShared.WriteAuditAsync(conn, tx, caller, "partner.updated", "partner", id.ToString(), BuildPartnerAudit(input, code), now, tok);
            return await LoadPartnerViewAsync(conn, id, tok, tx);
        }, ct);

        return PlatformShared.JsonOk(updated);
    }

    private static JsonObject BuildPartnerAudit(PartnerInput input, string code) => new()
    {
        ["name"] = input.Name,
        ["kind"] = input.Kind,
        ["status"] = input.Status,
        ["referralCode"] = code,
        ["commissionPercent"] = PlatformShared.FormatMoney(input.CommissionPercent),
        ["commissionMonths"] = input.CommissionMonths
    };
}
