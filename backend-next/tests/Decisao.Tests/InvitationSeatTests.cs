using System.Net.Http.Json;
using Decisao.Api.Common.Validation;
using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    [Fact]
    public async Task LastInvitationSeatIsSharedAcrossCompaniesAndReleasedOnCancellation()
    {
        var document = Cnpj.WithDigits("861042370001");
        var sibling = Cnpj.WithDigits("861042370002");
        using var owner = Client();
        var signup = await Call(owner,"signup",Signup(document),201);
        Use(owner,signup);
        var actor = Id(signup.GetProperty("user"));
        var tenant = await VerticalTenant(actor);
        await AddSiblingCompany(actor,sibling);
        CompanyScope scope;
        await using (var conn = await db.Source.OpenConnectionAsync())
        await using (var tx = await conn.BeginTransactionAsync())
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Parameters.AddWithValue("actor",actor);
            cmd.CommandText = "SELECT set_config('app.actor_id',@actor::text,true)";
            await cmd.ExecuteNonQueryAsync();
            cmd.Parameters.AddWithValue("doc",document);
            cmd.CommandText = "SELECT company_id FROM identity.company_user WHERE document=@doc";
            var company = Assert.IsType<Guid>(await cmd.ExecuteScalarAsync());
            await tx.CommitAsync();
            await conn.CloseAsync();
            scope = new CompanyScope(tenant,company,actor,Ids.New());
            await db.Session.RunAsync(scope, (ctx,_) =>
            {
                ctx.Add(new Subscription(tenant,Ids.New(),2));
                return Task.FromResult(true);
            });
        }
        async Task<Guid> Role() => Id((await Call(owner,"../roles")).EnumerateArray().Single(x => Value(x,"code") == "seller"));
        const string path = "../users/invitations";
        var roleIds = new[] { await Role() };
        var mails = new[] { Email("seat-first"),Email("seat-second") };
        var responses = await Task.WhenAll(mails.Select(email => owner.PostAsJsonAsync(path,new { email,roleIds })));
        Assert.Equal(new[] { 201,409 },responses.Select(x => (int)x.StatusCode).Order());
        var winner = responses[0].IsSuccessStatusCode ? 0 : 1;
        var first = Id(Assert.Single((await Call(owner,path)).EnumerateArray()));
        Use(owner,await Call(owner,"switch-tenant",new { tenantId = sibling }));
        var second = await Create(owner,"users/invitations",new { email=mails[winner].ToUpperInvariant(),roleIds=new[] { await Role() } });
        (await owner.DeleteAsync(path+"/"+second)).EnsureSuccessStatusCode();
        Use(owner,await Call(owner,"switch-tenant",new { tenantId = document }));
        var next = new { email=mails[1-winner],roleIds };
        Assert.Equal("user_limit_reached",Value(await Call(owner,path,next,409),"code"));
        (await owner.DeleteAsync(path+"/"+first)).EnsureSuccessStatusCode();
        await Call(owner,path,next,201);
        using var guest = Client();
        var token = await Link(next.email,"invite");
        var accepted = await Call(guest,"invitations/"+token+"/accept",new { name="Guest",password=Password });
        var id = Id(accepted.GetProperty("user"));
        var extra = new { email=Email("seat-extra"),roleIds };
        await Call(owner,path,extra,409);
        (await owner.PutAsJsonAsync("../users/"+id,new { status="suspended",roleIds })).EnsureSuccessStatusCode();
        var invite = Id(await Call(owner,path,extra,201));
        Assert.Equal(System.Net.HttpStatusCode.Conflict,
            (await owner.PutAsJsonAsync("../users/"+id,new { status="active",roleIds })).StatusCode);
        await db.Session.RunAsync(scope, async (ctx,ct) =>
        {
            var pending = await ctx.Set<Invitation>().SingleAsync(x => x.Id == invite,ct);
            pending.ExpiresAt = DateTime.UtcNow.AddMinutes(-1);
            return true;
        });
        (await owner.PutAsJsonAsync("../users/"+id,new { status="active",roleIds })).EnsureSuccessStatusCode();
        await Call(owner,path+"/"+invite+"/resend",new {},409);
    }
}
