using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Shared;

/// <summary>Keeps the permission table in step with the catalog, at every start</summary>
public static class PermissionSync
{
    public static async Task Run(AppDbContext db)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var codes = Catalog.Permissions.Select(p => p.Code).ToArray();
        // One statement for the catalog (unnest of the three columns), then the codes that left
        await db.Sql.Execute($"""
            insert into permission (code, module, description)
            select * from unnest({codes}, {Catalog.Permissions.Select(p => p.Module).ToArray()}, {Catalog.Permissions.Select(p => p.Description).ToArray()})
            on conflict (code) do update set module = excluded.module, description = excluded.description
            """);
        await db.Sql.Execute($"delete from permission where code <> all({codes})");
        await tx.CommitAsync();
    }
}
