namespace Decisao.Core.Api.Infrastructure.Data;

/// <summary>
/// Zero-reflection Native AOT generic CRUD engine for multi-tenant tables (company_uuid + id UUIDv7).
/// </summary>
public static partial class GenericCrudEngine
{
    public static RouteGroupBuilder MapCrudResource(this IEndpointRouteBuilder routes, string prefix, ResourceSpec spec, string tag,
        bool joinDetailAccess = false)
    {
        var group = routes.MapGroup(prefix).WithTags(tag);
        if (spec.RowSecurity && joinDetailAccess)
            throw new InvalidOperationException("Scoped reads require an authenticated caller before loading the detail.");
        var detailSql = joinDetailAccess ? BuildAuthorizedDetailSql(spec) : null;

        MapListAndCount(group, spec);
        MapExport(group, spec);
        MapTrash(group, spec);
        MapDetail(group, spec, detailSql);
        MapRevisions(group, spec);
        MapWrites(group, spec);
        MapDeleteAndRestore(group, spec);
        return group;
    }
}
