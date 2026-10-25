namespace Decisao.Api.Core;

/// <summary>
/// The company of the shared tables: the query filters of AppDb take tenant_id from the
/// Tenant of the context, and raw SQL compares tenant_id with it explicitly
/// </summary>
public static class Tenancy
{
    /// <summary>Runs work as the given company (the query filters change), and comes back when it ends</summary>
    public static async Task<T> InCompany<T>(AppDb db, string companyId, Func<Task<T>> work)
    {
        var previous = db.Tenant.CompanyId;
        db.Tenant.CompanyId = companyId;
        try
        {
            return await work();
        }
        finally
        {
            db.Tenant.CompanyId = previous;
        }
    }

    public static async Task InCompany(AppDb db, string companyId, Func<Task> work) =>
        await InCompany(db, companyId, async () =>
        {
            await work();
            return true;
        });
}
