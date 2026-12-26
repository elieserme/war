using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

public sealed partial class SyncTests
{
    [Theory]
    [InlineData("desktop")]
    [InlineData("mobile")]
    public async Task ChangingStoresResetsTheCursorAndRebuildsOnlyTheNewStore(string profile)
    {
        var owner = await Api.SignUp("Loja A");
        var first = await Store(owner);
        var second = await Api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial 2" });
        var manager = await Api.Member(owner, "manager");
        var memberId = await Api.MemberId(owner, manager.Email);
        var role = await Api.RoleId(owner, "manager");
        async Task RestrictTo(string storeId)
        {
            (await Api.Put($"/v1/users/{memberId}",
                new { roleIds = new[] { role }, storeIds = new[] { storeId }, status = "active" }, owner)).Expect(200);
        }

        var query = "&profile=" + profile;
        await RestrictTo(first);
        var (original, cursor) = await FetchChanges(manager, "", 100, query);
        Assert.Equal([first], Of(original, "store").Keys);

        await RestrictTo(second);
        (await Api.Get($"/v1/sync/changes?profile={profile}&since={Uri.EscapeDataString(cursor)}", manager))
            .Problem(410, "sync_reset");
        var (rebuilt, _) = await FetchChanges(manager, "", 100, query);
        Assert.Equal([second], Of(rebuilt, "store").Keys);
    }

    [Fact]
    public async Task RevocationIsScopedToTheCompanyEvenWhenTheDeviceIdIsShared()
    {
        var first = await Api.SignUp("Loja A");
        var second = await Api.SignUp("Loja B");
        var id = Values.UuidV7();
        var device = $"/v1/sync/devices/{id}";
        var path = $"/v1/sync/changes?profile=mobile&deviceId={id}&limit=1";
        (await Api.Put(device, Device("android", 2), first)).Expect(201);
        (await Api.Put(device, Device("android", 3), second)).Expect(201);
        var cursor = (await Api.Get(path, second)).Expect(200).S("cursor");

        (await Api.Delete(device, first)).Expect(204);
        (await Api.Get(path, first)).Problem(401, "device_revoked");
        (await Api.Get($"/v1/sync/events?deviceId={id}", first)).Problem(401, "device_revoked");
        (await Api.Get(path + "&since=" + Uri.EscapeDataString(cursor), second)).Expect(200);
        Assert.Equal("3", (await Api.Get(device, second)).Expect(200).S("pending"));
    }
}
