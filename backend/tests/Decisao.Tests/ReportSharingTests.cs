using System.Net;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Checks tenant publication authority and preserves each reader's store and cost restrictions.</summary>
    [Fact]
    public async Task ReportSharingRequiresAllCompaniesForTenantAndKeepsReaderPermissions()
    {
        const string versions = "../reports/sales-item-totals/versions";
        const string shares = "../reports/sales-item-totals/shares";
        var original = Cnpj.WithDigits("870012340071");
        var sibling = Cnpj.WithDigits("870012340072");
        using var owner = Client();
        var signup = await Call(owner, "signup", Signup(original), 201);
        Use(owner, signup);
        var actor = Id(signup.GetProperty("user"));
        await AddSiblingCompany(actor, sibling);
        var storeId = (await Call(owner, "me")).GetProperty("stores")[0].GetGuid();
        var role = (await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller");
        var email = Email("report-author");
        await Create(owner, "users/invitations", new { email, roleIds = new[] { Id(role) }, storeIds = new[] { storeId } });
        using var seller = Client();
        Use(seller, await Call(seller, "invitations/" + await Link(email, "invite") + "/accept", new { name = "Author", password = Password }));
        var draft = new { reportId = Ids.New(), operationId = Ids.New(), expectedRevision = 0, name = "Sales",
            columns = new[] { "netSales" }, groupBy = "day", dateFrom = "2024-02-01", dateTo = "2024-02-29" };
        await Call(seller, versions, draft);
        var local = new { id = Ids.New(), draft.reportId, revision = 1, audience = "company" };
        await Call(seller, shares, local with { audience = "tenant" }, 403);
        await Call(owner, shares, local, 404);
        await Call(seller, shares, local, 204);
        await Call(seller, shares, local, 204);
        Assert.Single((await Call(owner, shares)).GetProperty("items").EnumerateArray());
        Assert.Empty((await Call(owner, versions)).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync(shares + "/" + local.id)).StatusCode);
        var restricted = draft with { reportId = Ids.New(), operationId = Ids.New(), columns = new[] { "grossMargin" } };
        await Call(owner, versions, restricted);
        var global = local with { id = Ids.New(), reportId = restricted.reportId, audience = "tenant" };
        await Call(owner, shares, global, 204);
        Assert.Empty((await Call(seller, shares)).GetProperty("items").EnumerateArray());
        await Call(owner, versions, new { draft.reportId, draft.operationId, draft.expectedRevision, draft.name,
            draft.columns, draft.groupBy, draft.dateFrom, draft.dateTo, storeId });
        await Call(owner, shares, global with { id = Ids.New(), reportId = draft.reportId }, 422);
        using var outsider = await Shop("870012340073");
        Assert.Empty((await Call(outsider, shares)).GetProperty("items").EnumerateArray());
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = sibling }));
        var visible = (await Call(owner, shares)).GetProperty("items");
        Assert.Single(visible.EnumerateArray());
        Assert.Equal("grossMargin", visible[0].GetProperty("columns")[0].GetString());

        // A third company without this owner must immediately suspend tenant-wide access.
        var tenant = await VerticalTenant(actor);
        var scope = db.Scope(tenant) with { ActorId = actor };
        await db.Session.RunAsync(scope, (ctx, _) => {
            ctx.Add(new Company(tenant, scope.CompanyId, Cnpj.WithDigits("870012340074"), "Third"));
            return Task.FromResult(true);
        });
        Assert.Empty((await Call(owner, shares)).GetProperty("items").EnumerateArray());
        Use(owner, await Call(owner, "switch-tenant", new { tenantId = original }));
        await Call(owner, shares, global, 403);
        Assert.Equal(HttpStatusCode.NoContent, (await owner.DeleteAsync(shares + "/" + global.id)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await seller.DeleteAsync(shares + "/" + local.id)).StatusCode);
        await Call(seller, shares, local, 409);
        Assert.Empty((await Call(owner, shares)).GetProperty("items").EnumerateArray());
    }
}
