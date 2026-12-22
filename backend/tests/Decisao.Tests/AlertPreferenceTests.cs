using System.Net.Http.Json;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Checks how stored preferences control alert selection and delivery.</summary>
    private async Task VerifyPreferences(HttpClient c,HttpClient other,string fiscal,IConfiguration config,DispatchScope scope)
    {
        var route=fiscal+"/alert-settings";
        await Call(c,route,status:409);
        const string prefix="FiscalAlerts:Targets:0:";
        config[prefix+"TenantId"]=scope.TenantId.ToString();
        config[prefix+"CompanyId"]=scope.CompanyId.ToString();
        config[prefix+"StoreId"]=scope.StoreId.ToString();
        config[prefix+"Recipient"]="manager@example.invalid";
        config[prefix+"AdditionalRecipients:0"]="second@example.invalid";
        var target=new FiscalTarget(scope.TenantId,scope.CompanyId,scope.StoreId,"manager@example.invalid",
            AdditionalRecipients:["second@example.invalid"]);
        await Call(other,route,status:404);
        var initial=await Call(c,route);
        Assert.Equal(0,initial.GetProperty("policy").GetProperty("revision").GetInt32());
        Assert.Equal(2,initial.GetProperty("allowed").GetArrayLength());
        var policy=new FiscalPreferences(0,true,target.Allowed,"critical",1320,360,["certificate_invalid"]);
        // Saves a proposed preference revision and checks its HTTP result.
        async Task Save(FiscalPreferences input,int expected)
        {
            using var response=await c.PutAsJsonAsync(route,input);
            Assert.Equal(expected,(int)response.StatusCode);
        }
        await Save(policy with {Recipients=["unknown@example.invalid"]},422);
        await Save(policy with {Categories=["unknown"]},422);
        await Save(policy with {StartMinute=1},422);
        await Save(policy,200);
        await Save(policy,409);
        Assert.Equal(1,(await Call(c,route)).GetProperty("policy").GetProperty("revision").GetInt32());
        var clock=new DispatchClock {Time=new DateTimeOffset(DateTime.UtcNow.Date.AddDays(8).AddHours(1))};
        var scanner=new FiscalNotifications(db.Session,clock);
        var protector=TestKeys.CreateProtector(MailMessageData.Purpose);
        // Runs one alert scan with the test protection provider.
        Task<int> Scan()=>scanner.Scan(target,scope.WorkerId,value=>protector.Protect(value),default);
        Assert.Equal(2,await Scan());
        Assert.Equal(0,await Scan());
        var queue=new MailQueue(db.Source);
        Assert.True(await queue.Dispatch((_,_)=>throw new OutsideAlertWindow(),default));
        await using (var deferred=db.Source.CreateCommand("""
            UPDATE identity.mail_outbox SET next_attempt=now()
            WHERE sent_at IS NULL AND attempts=0 AND next_attempt>now() AND payload<>''
            """))
            Assert.Equal(1,await deferred.ExecuteNonQueryAsync());
        var alerts=await Deliver();
        Assert.Equal(2,alerts.Count);
        Assert.All(alerts,a=>Assert.Equal("certificate_invalid",a.Alert!.Kind));
        var notice=alerts.First().Alert!;
        // Prepares a queued alert for the selected test mailbox.
        Task<System.Net.Mail.MailMessage?> Prepare(string address)=>scanner.Prepare(target,scope.WorkerId,notice,address,"from@example.invalid",default);
        using var draft=await Prepare(target.Recipient);
        Assert.NotNull(draft);
        clock.Time=clock.Time.AddHours(8);
        await Assert.ThrowsAsync<OutsideAlertWindow>(()=>Prepare(target.Recipient));
        await Save(policy with {Revision=1,Recipients=["second@example.invalid"],StartMinute=0,EndMinute=0},200);
        Assert.Null(await Prepare(target.Recipient));
        using var allowed=await Prepare("second@example.invalid");
        Assert.NotNull(allowed);
        clock.Time=clock.Time.AddDays(1);
        Assert.Equal(1,await Scan());
        await Save(policy with {Revision=2,Enabled=false},200);
        Assert.True(await queue.Dispatch((_,_)=>throw new SuppressedFiscalAlert(),default));
        await using (var suppressed=db.Source.CreateCommand("""
            SELECT count(*) FROM identity.mail_outbox WHERE sent_at IS NULL AND next_attempt='infinity' AND payload=''
            """))
            Assert.Equal(1L,await suppressed.ExecuteScalarAsync());
        Assert.Null(await Prepare(target.Recipient));
        clock.Time=clock.Time.AddDays(1);
        Assert.Equal(0,await Scan());

        var history=fiscal+"/alert-history";
        await Call(other,history,status:404);
        await Call(c,history+"?filter=invalid",status:422);
        var changes=(await Call(c,history+"?filter=settings")).GetProperty("items");
        Assert.Equal(3,changes.GetArrayLength());
        var settings=changes[0].GetProperty("settings");
        Assert.Equal(2,settings.GetProperty("before").GetProperty("revision").GetInt32());
        Assert.False(settings.GetProperty("after").GetProperty("enabled").GetBoolean());
        Assert.Single((await Call(c,history+"?filter=suppressed")).GetProperty("items").EnumerateArray());
        var active=policy with {Recipients=["second@example.invalid"],StartMinute=0,EndMinute=0};
        await Save(active with {Revision=3},200);
        Assert.Equal(1,await Scan());
        for (int i=0;i<6;i++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(()=>queue.Dispatch((_,_)=>throw new IOException(),default));
            await using var reset=db.Source.CreateCommand("""
                UPDATE identity.mail_outbox SET next_attempt=now()
                WHERE sent_at IS NULL AND attempts BETWEEN 1 AND 5 AND payload<>''
                """);
            await reset.ExecuteNonQueryAsync();
        }
        var failed=(await Call(c,history+"?filter=failed")).GetProperty("items")[0];
        Assert.True(failed.GetProperty("canRetry").GetBoolean());
        Assert.Equal(6,failed.GetProperty("attempts").GetInt32());
        var retry=history+"/"+Id(failed)+"/retry";
        var input=new {id=Guid.CreateVersion7(),reason="Servidor disponível novamente"};
        await Call(other,retry,input,404);
        await Call(c,retry,input with {reason="curto"},422);
        await Save(active with {Revision=4,Enabled=false},200);
        await Call(c,retry,input,409);
        await Save(active with {Revision=5},200);
        await Call(c,retry,input,202);
        await Call(c,retry,input);
        await Call(c,retry,input with {id=Guid.CreateVersion7()},409);
        var sent=Assert.Single(await Deliver());
        Assert.Equal(clock.Time.UtcDateTime,sent.Alert!.ObservedAt);
        var accepted=(await Call(c,history+"?filter=accepted")).GetProperty("items")[0];
        Assert.Equal(input.id,Id(accepted));
        Assert.Equal(Id(failed),accepted.GetProperty("retryOf").GetGuid());
        Assert.False(accepted.GetProperty("canRetry").GetBoolean());
        await Call(c,history+"/"+input.id+"/retry",input with {id=Guid.CreateVersion7()},409);
    }
}
