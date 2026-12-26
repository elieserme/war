using System.Globalization;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private static async Task<CrudRecord> FindVisibleForUpdateAsync(DbWriteTx tx, CallerContext caller, Guid id, CancellationToken ct)
    {
        var existing = await GenericCrudEngine.FindRecordAsync(tx.Connection, tx.Transaction, caller.CompanyId, OrderSpec, id, true, ct)
            ?? throw ProblemException.NotFound();
        caller.RequireStoreAccess(existing.GetGuid("storeId"));
        if (!OrderSpec.Hooks.CanSee(caller, existing))
            throw ProblemException.NotFound();
        return existing;
    }

    private static async Task RequireActiveMemberAsync(DbWriteTx tx, Guid userId, string field, CancellationToken ct)
    {
        var cmd = tx.Sql("select exists (select 1 from membership where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and user_id = $2 and status = 'active')");
        if ((bool)(await cmd.ExecuteScalarAsync([tx.TenantId, userId], ct))! is false)
            throw ProblemException.Invalid(field, "O usuário não é um membro ativo da empresa.");
    }

    private sealed partial class ServiceOrderHooks
    {
        public void Scope(CallerContext caller, SqlQueryBuilder where)
        {
            if (!caller.Can(ViewAllPermission))
                where.Push(" and (technician_id = ").Bind(caller.UserId).Push(" or attendant_id = ").Bind(caller.UserId).Push(")");
        }

        public bool CanSee(CallerContext caller, CrudRecord record) =>
            caller.Can(ViewAllPermission) ||
            record.GetGuid("technicianId") == caller.UserId ||
            record.GetGuid("attendantId") == caller.UserId;

        public bool ShouldMaskChildField(CallerContext caller, CrudRecord record, ChildSpec child, FieldSpec field)
        {
            if (child.JsonName == "equipments" && field.JsonName == "passwordHint")
                return !caller.Can(ViewAllPermission) && record.GetGuid("technicianId") != caller.UserId;
            if (child.JsonName == "items" && field.JsonName == "unitCost")
                return !caller.Can(ProductsEndpoints.ViewCostPermission);
            return false;
        }

        public void Filter(IQueryCollection query, SqlQueryBuilder where, ITenantContext caller)
        {
            foreach (var (param, col, addDays) in new[]
            {
                ("openedFrom", "opened_at >= ", 0),
                ("openedTo", "opened_at < ", 1),
                ("promisedFrom", "promised_at >= ", 0),
                ("promisedTo", "promised_at < ", 1)
            })
            {
                var raw = query[param].FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    if (!DateOnly.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        throw ProblemException.BadRequest($"Valor inválido no filtro '{param}'.");
                    var instant = new DateTimeOffset(d.AddDays(addDays).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(-3)).ToUniversalTime();
                    where.Push(" and " + col).Bind(instant);
                }
            }

            if (string.Equals(query["overdue"].FirstOrDefault(), "true", StringComparison.OrdinalIgnoreCase))
            {
                where.Push(" and promised_at < ").Bind(DateTimeOffset.UtcNow)
                     .Push(" and status not in ('completed', 'delivered', 'cancelled')");
            }

            var qText = query["q"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(qText))
            {
                var escaped = qText.Trim().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
                var pattern = $"%{escaped}%";
                where.Push(" and (")
                     .Push("public.search_text(code::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(contact_name::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(reported_issue::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or customer_id in (select id from active_partner where company_uuid = service_order.company_uuid and public.search_text(name::text) like public.search_text(").Bind(pattern).Push("))")
                     .Push(" or exists (select 1 from active_service_order_equipment e where e.company_uuid = service_order.company_uuid and e.service_order_id = service_order.id and (")
                     .Push("public.search_text(e.serial_number::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(e.imei::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(e.model::text) like public.search_text(").Bind(pattern).Push(")")
                     .Push(" or public.search_text(e.equipment_type::text) like public.search_text(").Bind(pattern).Push(")))")
                     .Push(")");
            }
        }
    }
}
