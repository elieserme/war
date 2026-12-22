using System.Net.Http.Json;
using System.Text.Json;
using Decisao.Domain;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Verifies persistent device numbers, company isolation and revocation.</summary>
    [Fact]
    public async Task SyncDeviceNumbersAreStableScopedAndRevocable()
    {
        using var owner = await Shop("791044140001");
        using var other = await Shop("791044150001");
        const string devices = "../sync/devices";
        var id = Ids.New();
        var path = devices + "/" + id;
        var body = new { platform = "android", pending = 2, pushToken = "synthetic-test-token" };
        var first = await owner.PutAsJsonAsync(path,body);
        Assert.Equal(201,(int)first.StatusCode);
        Assert.DoesNotContain(body.pushToken,await first.Content.ReadAsStringAsync());
        var update = await owner.PutAsJsonAsync(path,new { platform = "android",pending = 1 });
        Assert.Equal(200,(int)update.StatusCode);
        var device = await update.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1,device.GetProperty("number").GetInt32());
        Assert.True(device.GetProperty("hasPushToken").GetBoolean());
        Assert.Equal(1,device.GetProperty("pending").GetInt32());
        await Call(other,path,status:404);
        Assert.Empty((await Call(other,devices)).EnumerateArray());
        Assert.Equal(201,(int)(await other.PutAsJsonAsync(path,body)).StatusCode);
        Assert.Equal(409,(int)(await owner.PutAsJsonAsync(path,body with { platform = "ios" })).StatusCode);
        Assert.Equal(422,(int)(await owner.PutAsJsonAsync(path,body with { pending = -1 })).StatusCode);
        using var query = db.Source.CreateCommand("SELECT count(*) FROM catalog.sync_device");
        Assert.Equal(0L,await query.ExecuteScalarAsync());
        Assert.Equal(204,(int)(await owner.DeleteAsync(path)).StatusCode);
        Assert.Equal(204,(int)(await owner.DeleteAsync(path)).StatusCode);
        Assert.False((await Call(owner,path)).GetProperty("hasPushToken").GetBoolean());
        var refused = await owner.PutAsJsonAsync(path,body);
        Assert.Equal(401,(int)refused.StatusCode);
        Assert.Equal("device_revoked",Value(await refused.Content.ReadFromJsonAsync<JsonElement>(),"code"));
        await Call(owner,"../sync/changes?deviceId="+id,status:401);
        Assert.Equal(200,(int)(await other.PutAsJsonAsync(path,body)).StatusCode);
        var second = await owner.PutAsJsonAsync(devices+"/"+Ids.New(),body);
        Assert.Equal(2,(await second.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("number").GetInt32());
    }
}
