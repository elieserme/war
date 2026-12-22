using Decisao.Domain;
using Decisao.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Xunit;

namespace Decisao.Tests;

public sealed partial class IdentityTests
{
    /// <summary>Checks alert thresholds and stable notification identity within a day.</summary>
    [Fact]
    public void FiscalNoticeThresholdsAndDailyIdentity()
    {
        var now=new DateTime(2026,12,18,0,0,0,DateTimeKind.Utc);
        Assert.Equal("certificate_missing",FiscalNotice.Certificate(now,null,null));
        Assert.Equal("certificate_invalid",FiscalNotice.Certificate(now,now.AddDays(-3),now));
        Assert.Equal("certificate_invalid",FiscalNotice.Certificate(now,now.AddDays(1),now.AddDays(40)));
        Assert.Equal("certificate_expiring",FiscalNotice.Certificate(now,now,now.AddDays(30)));
        Assert.Null(FiscalNotice.Certificate(now,now,now.AddDays(30).AddSeconds(1)));
        var alert=new FiscalNotice(Ids.New(),Ids.New(),Ids.New(),"rejected",1,now);
        Assert.True(Ids.IsV7(alert.DailyId()));
        Assert.Equal(alert.DailyId(),(alert with {Count=3,ObservedAt=now.AddHours(23)}).DailyId());
        Assert.NotEqual(alert.DailyId(),(alert with {ObservedAt=now.AddDays(1)}).DailyId());
        Assert.NotEqual(alert.DailyId(),(alert with {CompanyId=Ids.New()}).DailyId());
        Assert.NotEqual(alert.DailyId(),(alert with {Kind="overdue"}).DailyId());
        Assert.NotEqual(alert.DailyId(),(alert with {StoreId=Ids.New()}).DailyId());
    }

    /// <summary>Exercises notification selection and delivery for a fiscal target.</summary>
    private async Task VerifyNotifications(DispatchScope scope)
    {
        var clock=new DispatchClock();
        var sender=new FiscalNotifications(db.Session,clock);
        var target=new FiscalTarget(scope.TenantId,scope.CompanyId,scope.StoreId,"manager@example.invalid","critical");
        var keys=TestKeys.CreateProtector(MailMessageData.Purpose);
        // Runs the sender against a target using isolated test keys.
        Task<int> Scan(FiscalTarget t)=>sender.Scan(t,scope.WorkerId,text=>keys.Protect(text),default);
        Assert.Equal(0,await Scan(target with {CompanyId=Ids.New()}));
        Assert.Equal(0,await Scan(target with {StoreId=Ids.New()}));
        Assert.Equal(new[]{0,1},(await Task.WhenAll(Scan(target),Scan(target))).Order());
        var mail=Assert.Single(await Deliver());
        Assert.Equal("fiscal_alert",mail.Template);
        var notice=Assert.IsType<FiscalNotice>(mail.Alert);
        Assert.Equal("mail_failed",notice.Kind);
        Assert.Equal(1,notice.Count);
        Assert.Equal(0,await Scan(target));
        const string from="sender@example.invalid";
        using var message=notice.Compose(from,mail.Recipient,[target]);
        Assert.Equal(System.Net.Mail.MailPriority.High,message.Priority);
        Assert.Empty(message.Attachments);
        Assert.Equal(target.Recipient,Assert.Single(message.To).Address);
        Assert.Throws<InvalidOperationException>(()=>notice.Compose(from,mail.Recipient,[target with {Recipient=from}]));
        Assert.Throws<InvalidOperationException>(()=>notice.Compose(from,mail.Recipient,[]));
        var all=target with {MinimumPriority="warning"};
        Assert.Equal(1,await Scan(all));
        var warning=Assert.IsType<FiscalNotice>(Assert.Single(await Deliver()).Alert);
        Assert.Equal("certificate_expiring",warning.Kind);
        Assert.Throws<InvalidOperationException>(()=>warning.Compose(from,mail.Recipient,[target]));
        using var normal=warning.Compose(from,mail.Recipient,[all]);
        Assert.Equal(System.Net.Mail.MailPriority.Normal,normal.Priority);
        Assert.Equal(0,await Scan(all));
        clock.Time=clock.Time.AddDays(6);
        Assert.Equal(2,await Scan(target));
        var tomorrow=await Deliver();
        Assert.Contains(tomorrow,m=>m.Alert?.Kind=="certificate_invalid");
        Assert.Contains(tomorrow,m=>m.Alert?.Kind=="mail_failed");
    }
}
