using Decisao.Api.Commercial;
using Decisao.Api.Fiscal;
using Decisao.Nfce;
using Xunit;

namespace Decisao.Tests;

public class DeferredNfceTests
{
    /// <summary>Checks that terminal and server agree on the deferred payment and reject mismatched metadata.</summary>
    [Theory]
    [InlineData("store_credit","05",1)]
    [InlineData("bank_slip","15",2)]
    public void ReviewedBalanceMatchesTerminal(string kind,string code,int count)
    {
        var term = Guid.CreateVersion7();
        var dues = Enumerable.Range(1,count).Select(i =>
            new ScheduledDue(term,"Teste",new DateOnly(2026,12,1).AddDays(15*i),10m/count)).ToArray();
        var cash = new PaidLine(Guid.CreateVersion7(),new(Guid.CreateVersion7(),5,1,7),"Entrada","cash");
        var line = new PaidLine(Guid.CreateVersion7(),new(Guid.CreateVersion7(),10,count,Schedule:dues),"Saldo",kind);
        var captured = NfePayments.Capture([cash,line],[],15,2,true)!;
        RetailPayment[] payments = [new(cash.Id,"cash",5,7,1),new(line.Id,kind,10,10,count)];
        Assert.Empty(RetailPayment.Details(payments,15));
        Assert.Equal(RetailPayment.Capture(payments,15).Entries,captured.Entries);
        Assert.Equal(new PaymentEntry(code,10,true),captured.Entries[1]);
        Assert.Equal(2m,captured.Change);
        Assert.Null(NfePayments.Capture([line],[],10,0,false));
        Assert.Null(NfePayments.Capture([line],[new(line.Id,Integration:2)],10,0,true));
        Assert.Null(NfePayments.Capture([line with { Payment = line.Payment with { Schedule = null } }],[],10,0,true));
        Assert.Null(NfePayments.Capture([line with { Payment = line.Payment with { ReceivedAmount = 11 } }],[],10,1,true));
    }
}
