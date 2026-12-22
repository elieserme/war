namespace Decisao.Domain.Fiscal;

public abstract class EstablishmentRow : ICompanyRow
{
    public Guid TenantId { get; init; }
    public Guid CompanyId { get; init; }
    public Guid StoreId { get; init; }
}

public sealed class Issuer : EstablishmentRow
{
    public required string Cnpj { get; init; }
    public string State { get; set; } = "";
    public string Municipality { get; set; } = "";
    public string Regime { get; set; } = "";
    public string? StateRegistration { get; set; }
    public string? MunicipalRegistration { get; set; }
    public string? ServiceProvider { get; set; }
    public int Revision { get; set; }
}

public sealed class SigningCredential : EstablishmentRow
{
    public required string Fingerprint { get; set; }
    public DateTime ValidFrom { get; set; }
    public DateTime ValidUntil { get; set; }
    public required byte[] ProtectedBundle { get; set; }
}

public sealed class NumberSeries : EstablishmentRow
{
    public Guid Id { get; init; } = Ids.New();
    public required string Environment { get; init; }
    public int Model { get; init; }
    public int Series { get; init; }
    public Guid? TerminalId { get; init; }
    public int LastNumber { get; private set; }

    /// <summary>Advances the series watermark without moving it backwards on out-of-order arrivals.</summary>
    public void ObserveTerminalNumber(int number)
    {
        if (Model != 65 || TerminalId == null || number is < 1 or > 999999999) throw new InvalidOperationException();
        LastNumber = Math.Max(LastNumber,number);
    }

    /// <summary>Allocates the next number in the fiscal series.</summary>
    public int? Reserve() => LastNumber >= 999999999 ? null : ++LastNumber;
}

public sealed class NumberReservation : EstablishmentRow
{
    public Guid DocumentId { get; init; }
    public Guid SeriesId { get; init; }
    public int Number { get; init; }
    public int IssuerRevision { get; init; }
    public DateTime ReservedAt { get; init; } = DateTime.UtcNow;
}
