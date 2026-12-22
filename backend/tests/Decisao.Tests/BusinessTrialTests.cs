using Decisao.Api.Common.Validation;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Checks that only an owner can start the trial and retries preserve its original boundary.</summary>
    [Fact]
    public async Task EssentialTrialRequiresOwnerAndNeverRenewsOnRetry()
    {
        using var owner = Client();
        using var member = Client();
        var signup = await Call(owner, "signup", Signup(Cnpj.WithDigits("861042370081")), 201);
        Use(owner, signup);
        var actor = Id(signup.GetProperty("user"));
        var tenant = await VerticalTenant(actor);
        const string plan = "../billing/plan";
        const string start = plan + "/trial";
        const string invite = "../users/invitations";
        var initial = await Call(owner, plan);
        Assert.Equal("essencial", Value(initial, "plan"));
        Assert.Equal("available", Value(initial, "trialStatus"));
        Assert.Equal(2, initial.GetProperty("maxUsers").GetInt32());
        Assert.Equal(1, initial.GetProperty("maxStores").GetInt32());
        var firstUsage = initial.GetProperty("usage");
        Assert.Equal(1, firstUsage.GetProperty("activeUsers").GetInt32());
        Assert.Equal(0, firstUsage.GetProperty("reservedSeats").GetInt32());
        Assert.Equal(1, firstUsage.GetProperty("stores").GetInt32());
        var store = new { name = "Second" };
        Assert.Equal("store_limit_reached", Value(await Call(owner, "../stores", store, 409), "code"));
        var roleIds = new[] { Id((await Call(owner, "../roles")).EnumerateArray().Single(r => Value(r, "code") == "seller")) };
        var email = Email("trial-seller");
        await Call(owner, invite, new { email, roleIds }, 201);
        var extra = new { email = Email("trial-extra"), roleIds };
        Assert.Equal("user_limit_reached", Value(await Call(owner, invite, extra, 409), "code"));
        Use(member, await Call(member, "invitations/" + await Link(email, "invite") + "/accept",
            new { name = "Member", password = Password }));
        await Call(member, start, new {}, 403);
        await Call(member, plan, status: 403);
        Assert.Equal("available", Value(await Call(owner, plan), "trialStatus"));
        var replies = await Task.WhenAll(Call(owner, start, new {}), Call(owner, start, new {}));
        var active = replies[0];
        Assert.Equal("empresarial", Value(active, "plan"));
        Assert.Equal(10, active.GetProperty("maxUsers").GetInt32());
        Assert.Equal(Value(active, "trialEndsAt"), Value(replies[1], "trialEndsAt"));
        Assert.Equal(TimeSpan.FromDays(14), active.GetProperty("trialEndsAt").GetDateTime() -
            active.GetProperty("trialStartedAt").GetDateTime());
        await Call(owner, "../stores", store, 201);
        for (var i = 0; i < 8; i++)
            await Call(owner, invite, new { email = Email("trial-reserved-" + i), roleIds }, 201);
        await Call(owner, invite, extra, 409);
        await db.Session.RunAsync(db.Scope(db.SecondTenantId), async (ctx, ct) => {
            Assert.Empty(await ctx.Set<BusinessTrial>().IgnoreQueryFilters().ToListAsync(ct));
            return true;
        });
        await db.ExpireTrial(tenant);
        var expired = await Call(owner, start, new {});
        Assert.Equal("expired", Value(expired, "trialStatus"));
        Assert.Equal("essencial", Value(expired, "plan"));
        var over = expired.GetProperty("usage");
        Assert.Equal(2, over.GetProperty("activeUsers").GetInt32());
        Assert.Equal(8, over.GetProperty("reservedSeats").GetInt32());
        Assert.Equal(2, over.GetProperty("stores").GetInt32());
        await Call(member, "me");
        Assert.Equal(2, (await Call(owner, "me")).GetProperty("stores").GetArrayLength());
        await Call(owner, "../stores", new { name = "Third" }, 409);
        await Call(owner, invite, extra, 409);
        using var reserved = Client();
        await Call(reserved, "invitations/" + await Link(Email("trial-reserved-0"), "invite") + "/accept",
            new { name = "Reserved", password = Password });
        var transferred = (await Call(owner, plan)).GetProperty("usage");
        Assert.Equal(3, transferred.GetProperty("activeUsers").GetInt32());
        Assert.Equal(7, transferred.GetProperty("reservedSeats").GetInt32());
        using var isolated = Client();
        Use(isolated, await Call(isolated, "signup", Signup(Cnpj.WithDigits("861042370082")), 201));
        var independent = (await Call(isolated, plan)).GetProperty("usage");
        Assert.Equal(firstUsage.GetRawText(), independent.GetRawText());
    }
}
