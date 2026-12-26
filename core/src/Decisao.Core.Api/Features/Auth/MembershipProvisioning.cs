using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Auth;

internal static partial class AuthParitySupport
{
    public static async Task EnqueueEmailAsync(
        DbWriteTx tx,
        string? companyId,
        string toEmail,
        string template,
        JsonObject payload,
        CancellationToken ct)
    {
        await tx.Sql("""
            insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, created_at)
            values ($1, $2, $3, $4, $5, 'pending', 0, $6, $6)
            """).ExecuteAsync([
            Guid.CreateVersion7(),
            string.IsNullOrEmpty(companyId) ? (object)DBNull.Value : companyId,
            toEmail,
            template,
            PgSql.Typed(NpgsqlDbType.Jsonb, SerializeJson(payload)),
            tx.Now
        ], ct);
    }

    public static async Task CheckSubscriptionUsersAsync(DbWriteTx tx, string companyId, CancellationToken ct)
    {
        string? planName = null;
        int? maxUsers = null;

        {
            var subCmd = tx.Sql("""
                select p.name, case when p.max_users is null then null else least(2147483647, p.max_users + coalesce((select sum(a.quantity) from seat_addon a
                    join annual_seat_cycle c on (c.tenant_id,c.company_uuid,c.id)=(a.tenant_id,a.company_uuid,a.cycle_id)
                    where a.tenant_id=s.tenant_id and a.company_uuid=s.company_uuid and a.deleted_at is null and c.deleted_at is null
                        and not exists (
                            select 1 from invoice i where i.tenant_id=a.tenant_id and i.company_uuid=a.company_uuid
                                and i.id=a.invoice_id and i.status in ('refunded','void'))
                        and (now() at time zone 'America/Sao_Paulo')::date >= c.starts_on
                        and (now() at time zone 'America/Sao_Paulo')::date < c.ends_on),0))::int end
                from public.subscription s
                join public.plan p on p.id = s.plan_id
                where s.tenant_id = (select tenant_id from public.company where id = $1 and deleted_at is null)
                for update of s
                """);
            await using var r = await subCmd.ExecuteReaderAsync([companyId], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                return;
            planName = r.GetString(0);
            maxUsers = r.IsDBNull(1) ? null : r.GetInt32(1);
        }

        if (!maxUsers.HasValue)
            return;

        long usersCount;
        {
            var countCmd = tx.Sql("""
                select public.core_used_seats(public.core_tenant($1), $2)
                """);
            usersCount = (long)(await countCmd.ExecuteScalarAsync([companyId, tx.Now], ct))!;
        }

        if (usersCount > maxUsers.Value)
        {
            var plural = maxUsers.Value == 1 ? "1 usuário" : $"{maxUsers.Value} usuários";
            throw ProblemException.Conflict(
                "plan_limit",
                $"O plano {planName} permite até {plural}, contando os convites pendentes. Troque de plano em Configurações > Assinatura.");
        }
    }

    public static string BuildMembershipSnapshot(
        Guid id,
        Guid userId,
        string status,
        bool isOwner,
        string? jobTitle,
        decimal commissionPercent,
        Guid? defaultStoreId,
        DateTimeOffset joinedAt,
        IReadOnlyList<(Guid Id, string Code, string Name)> roles,
        IReadOnlyList<Guid> stores,
        string? extraTimestampField = null,
        DateTimeOffset? extraTimestampValue = null)
    {
        var rolesArr = new JsonArray();
        foreach (var r in roles)
        {
            rolesArr.Add((JsonNode)new JsonObject
            {
                ["id"] = r.Id.ToString(),
                ["code"] = r.Code,
                ["name"] = r.Name
            });
        }

        var storesArr = new JsonArray();
        foreach (var s in stores)
        {
            storesArr.Add((JsonNode)new JsonObject
            {
                ["id"] = s.ToString()
            });
        }

        var obj = new JsonObject
        {
            ["id"] = id.ToString(),
            ["userId"] = userId.ToString(),
            ["status"] = status,
            ["isOwner"] = isOwner,
            ["jobTitle"] = jobTitle,
            ["commissionPercent"] = Math.Round(commissionPercent, 4, MidpointRounding.ToEven).ToString("F4", CultureInfo.InvariantCulture),
            ["defaultStoreId"] = defaultStoreId?.ToString(),
            ["joinedAt"] = FormatInstant(joinedAt),
            ["roles"] = rolesArr,
            ["stores"] = storesArr
        };

        if (extraTimestampField is not null && extraTimestampValue.HasValue)
            obj[extraTimestampField] = FormatInstant(extraTimestampValue.Value);

        return SerializeJson(obj);
    }
}
