using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Tests.Features;

public sealed class BusinessDateTests
{
    [Fact]
    public void DefaultDatesChangeAtMidnightInSaoPaulo()
    {
        var midnight = new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateOnly(2026, 12, 31), BusinessDate.At(midnight.AddHours(-3)));
        Assert.Equal(new DateOnly(2026, 12, 31), BusinessDate.At(midnight.AddTicks(-1)));
        Assert.Equal(new DateOnly(2027, 1, 1), BusinessDate.At(midnight));
        Assert.Equal(new DateOnly(2027, 1, 1), BusinessDate.At(midnight.ToOffset(TimeSpan.FromHours(-5))));
    }
}
