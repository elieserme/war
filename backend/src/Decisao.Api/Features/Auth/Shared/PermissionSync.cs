using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.Auth.Shared;

/// <summary>Keeps the permission table in step with the catalog, at every start</summary>
public static class PermissionSync
{
    public static async Task Run(AppDbContext db)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        foreach (var p in Catalog.Permissions)
        {
            await db.Database.ExecuteSqlAsync($"""
                insert into permission (code, module, description) values ({p.Code}, {p.Module}, {p.Description})
                on conflict (code) do update set module = excluded.module, description = excluded.description
                """);
        }
        var codes = Catalog.Permissions.Select(p => p.Code).ToArray();
        await db.Database.ExecuteSqlAsync($"delete from permission where code <> all({codes})");
        await tx.CommitAsync();
    }
}
