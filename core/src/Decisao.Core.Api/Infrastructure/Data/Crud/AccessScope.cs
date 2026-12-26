using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Infrastructure.Data;

public static partial class GenericCrudEngine
{
    // Count shares visibility with list and export, but search filters belong only to list and export.
    private static SqlQueryBuilder BuildVisibleQuery(CallerContext caller, ResourceSpec spec, string prefix)
    {
        var where = new SqlQueryBuilder(prefix).BindTenant(caller);
        where.Push(" and deleted_at is null");
        ApplyStoreScope(caller, spec, where);
        spec.Hooks.Scope(caller, where);
        return where;
    }

    private static List<(string Key, string Value)> ExtractQueryParams(IQueryCollection query)
    {
        var list = new List<(string, string)>();
        foreach (var (k, vals) in query)
        {
            foreach (var v in vals)
                list.Add((k, v ?? string.Empty));
        }
        return list;
    }

    private static void ApplyStoreScope(CallerContext caller, ResourceSpec spec, SqlQueryBuilder where)
    {
        if (string.IsNullOrEmpty(spec.StoreJsonField) || !caller.HasStoreRestriction) return;
        var idx = spec.FieldIndex(spec.StoreJsonField);
        if (idx < 0) return;
        where.Push($" and {spec.Fields[idx].SqlColumn} = any(").Bind(caller.Access.StoreIds).Push(")");
    }

    private static bool CanCallerSee(CallerContext caller, ResourceSpec spec, CrudRecord record)
    {
        if (!string.IsNullOrEmpty(spec.StoreJsonField) && caller.HasStoreRestriction)
        {
            var storeId = record.GetGuid(spec.StoreJsonField);
            if (!storeId.HasValue || !caller.Access.StoreIds.Contains(storeId.Value))
                return false;
        }
        return spec.Hooks.CanSee(caller, record);
    }

    private static void EnforceRecordStoreScope(CallerContext caller, ResourceSpec spec, CrudRecord record)
    {
        if (string.IsNullOrEmpty(spec.StoreJsonField) || !caller.HasStoreRestriction) return;
        caller.RequireStoreAccess(record.GetGuid(spec.StoreJsonField));
    }
}
