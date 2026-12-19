namespace Decisao.Domain;

public interface ITenantRow
{
    Guid TenantId { get; }
}

public interface ICompanyRow : ITenantRow
{
    Guid CompanyId { get; }
}

public sealed class Tenant(Guid id, string name)
{
    public Guid Id { get; private set; } = id;
    public string Name { get; private set; } = name;
}

public sealed class Company(Guid tenantId, Guid id, string document, string legalName) : ITenantRow
{
    public Guid TenantId { get; private set; } = tenantId;
    public Guid Id { get; private set; } = id;
    public string Document { get; private set; } = document.Trim().ToUpperInvariant();
    public string LegalName { get; private set; } = legalName;
}

public sealed class Store(Guid tenantId, Guid companyId, string name) : ICompanyRow
{
    public Guid TenantId { get; private set; } = tenantId;
    public Guid CompanyId { get; private set; } = companyId;
    public Guid Id { get; private set; } = Ids.New();
    public string Name { get; private set; } = name;

    public void Rename(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Name = value.Trim();
    }
}

public sealed class Warehouse(Guid tenantId, Guid companyId, Guid storeId, string name) : ICompanyRow
{
    public Guid TenantId { get; private set; } = tenantId;
    public Guid CompanyId { get; private set; } = companyId;
    public Guid Id { get; private set; } = Ids.New();
    public Guid StoreId { get; private set; } = storeId;
    public string Name { get; private set; } = name;
    public string Code { get; set; } = "PRINCIPAL";
    public bool IsDefault { get; set; } = true;
    public bool AllowSale { get; set; } = true;
    public bool Active { get; set; } = true;
    public bool Archived { get; set; }
    public string? Location { get; set; }
    public void Rename(string value) => Name = value;
}
