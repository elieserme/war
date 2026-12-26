using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Users;

public static partial class UsersEndpoints
{
    // The authenticator and social providers belong to the user across all companies.
    private static async Task<bool> IsActiveInOtherCompanyAsync(
        DbWriteTx tx, Guid userId, string companyId, CancellationToken ct)
    {
        var cmd = tx.Sql("""
            select exists (
                select 1 from public.user_company
                where user_id = $1 and company_id <> $2 and status = 'active'
            )
            """);
        return (bool)(await cmd.ExecuteScalarAsync([userId, companyId], ct))!;
    }

    private static async Task<(string OwnerName, string TradeName)> GetOwnerAndCompanyNamesAsync(
        DbWriteTx tx, Guid ownerId, string companyId, CancellationToken ct)
    {
        string ownerName;
        {
            var oCmd = tx.Sql("select name from public.custom_user where id = $1");
            ownerName = (await oCmd.ExecuteScalarAsync([ownerId], ct) as string) ?? string.Empty;
        }

        string tradeName;
        {
            var cCmd = tx.Sql("select trade_name from public.company where id = $1");
            tradeName = (await cCmd.ExecuteScalarAsync([companyId], ct) as string) ?? string.Empty;
        }

        return (ownerName, tradeName);
    }
}
